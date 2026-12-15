using System.Reflection;
using Briosa.Worker.Control;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.Extensions.Configuration;
using Api = global::Briosa;

namespace Briosa.LicensedProbes.Tests;

/// <summary>One call as it reached the fake invoker, with its own copy of the request.</summary>
internal sealed record SilentRegressionCall(int Index, string Method, IMessage Request, CallOptions Options, string? Host)
{
    public string OperationId => SilentRegressionShipped.OperationId(Method);
}

/// <summary>
/// The shipped server code of this exact target, read by reflection because the server does not open
/// its internals to this test project. The command builder rejects any request the server would
/// reject, and the output contract names the outputs the server would report.
/// </summary>
internal static class SilentRegressionShipped
{
    private static readonly Dictionary<string, Type> Operations = Assembly.Load("Briosa.Server").GetTypes()
        .Where(static type => type.Name.EndsWith("Operation", StringComparison.Ordinal) &&
            type.GetProperty("Descriptor") is not null && type.GetProperty("OutputContracts") is not null)
        .ToDictionary(static type => Text(type.GetProperty("Descriptor")!.GetValue(null)!, "FullyQualifiedMethod"), StringComparer.Ordinal);

    private static readonly object Policy = CreatePolicy();

    public static string OperationId(string method) => Text(Descriptor(method), "OperationId");

    public static IReadOnlyList<string> Outputs(string method) =>
        [.. ((System.Collections.IEnumerable)Operations[method].GetProperty("OutputContracts")!.GetValue(null)!)
            .Cast<object>().Select(static contract => Text(contract, "FieldName"))];

    /// <summary>The execution record of a complete reply, with one row for each output in the shipped order.</summary>
    public static MpExecutionDetails Succeeded(string method)
    {
        var execution = new MpExecutionDetails { State = MpExecutionState.Succeeded, MpResultCode = 2 };
        execution.OutputRetrievals.Add(Outputs(method).Select(static output =>
            new OutputRetrievalDetails { FieldName = output, State = OutputRetrievalState.Retrieved }));
        return execution;
    }

    /// <summary>The server's own failure for a completed MP whose returned value it cannot map.</summary>
    public static RpcException ResultMappingFailure(string method, MpExecutionDetails execution) =>
        (RpcException)Assembly.Load("Briosa.Server").GetType("Briosa.Server.Services.GrpcOperationOutcomeMapper", throwOnError: true)!
            .GetMethod("CreateResultMappingFailure")!.Invoke(null, [OperationId(method), ReplaySafety.Safe, 1, execution])!;

    public static WorkerMpCommand CreateCommand(string method, IMessage request) =>
        (WorkerMpCommand)Operations[method].GetMethod("CreateCommand", [request.GetType()])!.Invoke(null, [request])!;

    /// <summary>What the standard profile decides for one request, as the server evaluates it before execution.</summary>
    public static string Decide(string method, IMessage request)
    {
        var evaluate = Policy.GetType().GetMethods().Single(static candidate =>
            candidate.Name == "EvaluateRequest" && candidate.GetParameters()[0].ParameterType == typeof(WorkerMpCommand));
        var decision = evaluate.Invoke(Policy, [CreateCommand(method, request), request, null])!;
        return decision.GetType().GetProperty("Kind")!.GetValue(decision)!.ToString()!;
    }

    private static object CreatePolicy()
    {
        var server = Assembly.Load("Briosa.Server");
        var registry = server.GetType("Briosa.Server.Operations.SpatialAnalyzerApi", throwOnError: true)!.GetProperty("Operations")!.GetValue(null);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([new("Briosa:Security:Operations:Profile", "standard")]).Build();
        return server.GetType("Briosa.Server.Security.OperationPolicy", throwOnError: true)!.GetMethod("Create")!
            .Invoke(null, [configuration, registry, null, null])!;
    }

    private static object Descriptor(string method) => Operations[method].GetProperty("Descriptor")!.GetValue(null)!;

    private static string Text(object source, string property) => (string)source.GetType().GetProperty(property)!.GetValue(source)!;
}

/// <summary>Typed and untyped failures as the server and gRPC report them.</summary>
internal static class SilentRegressionFailures
{
    // Text that must never reach a record. It stands for a path, a name and a returned value.
    public const string PrivateText = @"C:\Private\Job.xit64 1234567.890625";

    public static RpcException Typed(string operationId, OperationFailureKind kind, ExecutionDisposition disposition,
        MpExecutionDetails? execution = null, StatusCode status = StatusCode.FailedPrecondition) => Trailer(status, new OperationError
        {
            OperationId = operationId,
            Kind = kind,
            DiagnosticCode = PrivateText,
            ExecutionDisposition = disposition,
            MpExecution = execution
        }.ToByteArray());

    public static RpcException Trailer(StatusCode status, params byte[][] trailers)
    {
        var metadata = new Metadata();
        foreach (var trailer in trailers)
        {
            metadata.Add("briosa-operation-error-bin", trailer);
        }

        return new RpcException(new Status(status, PrivateText), metadata, PrivateText);
    }

    public static RpcException Untyped(StatusCode status) => Trailer(status);
}

/// <summary>
/// An invoker that records every call and answers it from a small model of a SpatialAnalyzer job. It
/// opens no connection. A test can distort a request before the model sees it (a setter fault), alter
/// a reply (a getter fault) or fail a call.
/// </summary>
internal sealed class SilentRegressionFakeServer : CallInvoker
{
    private static readonly Api.ObjectType[] DefaultTypes = [Api.ObjectType.PointGroup, Api.ObjectType.Plane, Api.ObjectType.Frame];

    private readonly Dictionary<(string? Collection, string? Name, Api.ObjectType Type), object> _objects = [];
    private readonly List<(Api.PointName Name, double[] Position)> _points = [];
    private readonly Dictionary<string, object> _variables = new(StringComparer.Ordinal);
    private int _open;

    public List<string> Collections { get; } = ["Main", "Reference"];

    public string ActiveCollection { get; set; } = "Main";

    public List<SilentRegressionCall> Calls { get; } = [];

    /// <summary>Changes the model's copy of a request. False leaves the job unchanged, with a success reply.</summary>
    public Func<IMessage, bool>? Distort { get; set; }

    public Action<SilentRegressionCall, IMessage>? Alter { get; set; }

    public Func<SilentRegressionCall, Exception?>? Fail { get; set; }

    /// <summary>How a call ends that delivered its reply. Without it, the call ends with OK and has no trailers.</summary>
    public Func<SilentRegressionCall, (Status Status, Metadata Trailers)>? Finish { get; set; }

    /// <summary>Every constructed collection also gets objects that the sweep did not construct.</summary>
    public bool AddsDefaultObjects { get; set; }

    /// <summary>Runs while the call is open, after it was recorded.</summary>
    public Action<SilentRegressionCall>? During { get; set; }

    public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
        Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request)
    {
        ArgumentNullException.ThrowIfNull(method);
        if (Interlocked.Increment(ref _open) != 1)
        {
            throw new InvalidOperationException("A second call was sent while one was open.");
        }

        var call = new SilentRegressionCall(Calls.Count, method.FullName, Copy((IMessage)request), options, host);
        Calls.Add(call);
        return new(AnswerAsync<TResponse>(call), Task.FromResult(new Metadata()),
            () => Finish?.Invoke(call).Status ?? Status.DefaultSuccess, () => Finish?.Invoke(call).Trailers ?? [], static () => { });
    }

    private async Task<TResponse> AnswerAsync<TResponse>(SilentRegressionCall call)
    {
        try
        {
            await Task.Yield();
            During?.Invoke(call);
            if (Fail?.Invoke(call) is { } failure)
            {
                throw failure;
            }

            _ = SilentRegressionShipped.CreateCommand(call.Method, call.Request);
            var request = Copy(call.Request);
            var applies = Distort?.Invoke(request) ?? true;
            var reply = Answer(call, request, applies);
            reply.Descriptor.FindFieldByName("execution").Accessor.SetValue(reply, SilentRegressionShipped.Succeeded(call.Method));
            Alter?.Invoke(call, reply);
            return (TResponse)reply;
        }
        finally
        {
            Interlocked.Decrement(ref _open);
        }
    }

    private static IMessage Copy(IMessage message) => message.Descriptor.Parser.ParseFrom(message.ToByteArray());

    private IMessage Answer(SilentRegressionCall call, IMessage request, bool applies)
    {
        // A lookup that finds nothing is an MP failure, as in SpatialAnalyzer.
        T Found<T>(object? value) => value is T found ? found : throw SilentRegressionFailures.Typed(
            call.OperationId, OperationFailureKind.MpFailure, ExecutionDisposition.Completed,
            new MpExecutionDetails { State = MpExecutionState.Failed, MpResultCode = 3 });
        T Variable<T>(string name) => Found<T>(_variables.GetValueOrDefault(name));
        IMessage Changed(IMessage reply, Action change)
        {
            if (applies)
            {
                change();
            }

            return reply;
        }

        return request switch
        {
            Api.GetNumberOfCollectionsRequest => new Api.GetNumberOfCollectionsResult { TotalCount = Collections.Count },
            Api.GetIthCollectionNameRequest r => new Api.GetIthCollectionNameResult
            {
                ResultantName = Found<string>(Collections.ElementAtOrDefault(r.CollectionIndex))
            },
            Api.GetActiveCollectionNameRequest => new Api.GetActiveCollectionNameResult { CurrentlyActiveCollectionName = ActiveCollection },
            Api.ConstructCollectionRequest r => Changed(new Api.ConstructCollectionResult(), () =>
            {
                Collections.Add(r.CollectionName.Name);
                ActiveCollection = r.MakeDefaultCollection ? r.CollectionName.Name : ActiveCollection;
                foreach (var type in AddsDefaultObjects ? DefaultTypes : [])
                {
                    _objects[(r.CollectionName.Name, "Default", type)] = string.Empty;
                }
            }),
            Api.SetOrConstructDefaultCollectionRequest r => Changed(new Api.SetOrConstructDefaultCollectionResult(), () =>
            {
                ActiveCollection = r.CollectionName.Name;
                if (!Collections.Contains(ActiveCollection))
                {
                    Collections.Add(ActiveCollection);
                }
            }),
            Api.ConstructPointInWorkingCoordinatesRequest r => Changed(new Api.ConstructPointInWorkingCoordinatesResult(), () =>
            {
                _points.Add((r.PointName, Components(r.WorkingCoordinates)));
                _objects[(r.PointName.CollectionName, r.PointName.GroupName, Api.ObjectType.PointGroup)] = string.Empty;
            }),
            Api.GetPointCoordinateRequest r => Coordinates(Found<double[]>(_points.Find(point => point.Name.Equals(r.PointName)).Position)),
            Api.GetNumberOfPointsInGroupRequest r => new Api.GetNumberOfPointsInGroupResult { TotalCount = Group(r.GroupName).Count() },
            Api.MakePointNameRefListFromGroupRequest r => new Api.MakePointNameRefListFromGroupResult
            {
                ResultantPointNameList = { Group(r.GroupName).Select(static point => point.Name) }
            },
            Api.MakeCollectionObjectNameRefListWildcardSelectionRequest r => new Api.MakeCollectionObjectNameRefListWildcardSelectionResult
            {
                ResultantCollectionObjectNameRefList =
                {
                    Selected(r.CollectionWildcardCriteria, r.ObjectWildcardCriteria)
                        .Where(key => r.ObjectType == Api.ObjectType.Any || r.ObjectType == key.Type)
                        .Select(static key => new Api.CollectionObjectName { CollectionName = key.Collection, ObjectName = key.Name, ObjectType = key.Type })
                }
            },
            Api.MakeCollectionItemNameRefListWildcardSelectionRequest r => new Api.MakeCollectionItemNameRefListWildcardSelectionResult
            {
                ResultantCollectionItemNameRefList =
                {
                    // The two enums give one type different numbers, so the types are matched by name.
                    Selected(r.CollectionWildcardCriteria, r.ItemWildcardCriteria)
                        .Select(static key => new Api.CollectionItemName { CollectionName = key.Collection, ItemName = key.Name, ItemType = Enum.Parse<Api.ItemType>(key.Type.ToString()) })
                        .Where(name => r.ItemType == Api.ItemType.Any || r.ItemType == name.ItemType)
                }
            },
            Api.FitGeometryToPointGroupRequest r => Changed(new Api.FitGeometryToPointGroupResult(), () =>
                _objects[Key(r.ResultingObjectName)] = Plane([.. Group(r.GroupToFit).Select(static point => point.Position)])),
            Api.GetPlanePropertiesRequest r => Found<Api.GetPlanePropertiesResult>(_objects.GetValueOrDefault(Key(r.PlaneName))).Clone(),
            Api.ConstructFrameRequest r => Changed(new Api.ConstructFrameResult(), () =>
                _objects[Key(r.NewFrameName)] = r.TransformInWorkingCoordinates),
            Api.GetWorkingTransformOfObjectFixedXyzRequest r => new Api.GetWorkingTransformOfObjectFixedXyzResult
            {
                Transform = Found<Api.Transform>(_objects.GetValueOrDefault(Key(r.ObjectName))).Clone()
            },
            Api.DecomposeTransformIntoVectorsOriginAndAxesRequest r => new Api.DecomposeTransformIntoVectorsOriginAndAxesResult
            {
                Origin = Column(r.Transform, 3),
                XAxis = Column(r.Transform, 0),
                YAxis = Column(r.Transform, 1),
                ZAxis = Column(r.Transform, 2)
            },
            Api.SetBooleanVariableRequest r => Changed(new Api.SetBooleanVariableResult(), () => _variables[r.Name] = r.Value),
            Api.GetBooleanVariableRequest r => new Api.GetBooleanVariableResult { Value = Variable<bool>(r.Name) },
            Api.SetIntegerVariableRequest r => Changed(new Api.SetIntegerVariableResult(), () => _variables[r.Name] = r.Value),
            Api.GetIntegerVariableRequest r => new Api.GetIntegerVariableResult { Value = Variable<int>(r.Name) },
            Api.SetDoubleVariableRequest r => Changed(new Api.SetDoubleVariableResult(), () => _variables[r.Name] = r.Value),
            Api.GetDoubleVariableRequest r => new Api.GetDoubleVariableResult { Value = Variable<double>(r.Name) },
            Api.SetStringVariableRequest r => Changed(new Api.SetStringVariableResult(), () => _variables[r.Name] = r.Value),
            Api.GetStringVariableRequest r => new Api.GetStringVariableResult { Value = Variable<string>(r.Name) },
            Api.SetVectorVariableRequest r => Changed(new Api.SetVectorVariableResult(), () => _variables[r.Name] = r.Value),
            Api.GetVectorVariableRequest r => new Api.GetVectorVariableResult { Value = Variable<Api.Vector>(r.Name).Clone() },
            Api.SetStringRefListVariableRequest r => Changed(new Api.SetStringRefListVariableResult(), () => _variables[r.Name] = r.Value.ToArray()),
            Api.GetStringRefListVariableRequest r => new Api.GetStringRefListVariableResult { Value = { Variable<string[]>(r.Name) } },
            Api.SetNamedDoubleListVariableRequest r => Changed(new Api.SetNamedDoubleListVariableResult(), () => _variables[r.Name] = r.DoubleListVariable.ToArray()),
            Api.GetNamedDoubleListVariableRequest r => new Api.GetNamedDoubleListVariableResult { DoubleListVariable = { Variable<double[]>(r.Name) } },
            Api.GetNamedDoubleListVariableMinMaxRequest r => new Api.GetNamedDoubleListVariableMinMaxResult
            {
                MinimumValue = Variable<double[]>(r.Name).Min(),
                MaximumValue = Variable<double[]>(r.Name).Max()
            },
            Api.SetTransformVariableRequest r => Changed(new Api.SetTransformVariableResult(), () => _variables[r.Name] = r.Value),
            Api.GetTransformVariableRequest r => new Api.GetTransformVariableResult { Value = Variable<Api.Transform>(r.Name).Clone() },
            Api.SetPointNameVariableRequest r => Changed(new Api.SetPointNameVariableResult(), () => _variables[r.Name] = r.Value),
            Api.GetPointNameVariableRequest r => new Api.GetPointNameVariableResult { Value = Variable<Api.PointName>(r.Name).Clone() },
            Api.SetPointNameRefListVariableRequest r => Changed(new Api.SetPointNameRefListVariableResult(), () => _variables[r.Name] = r.Value.ToArray()),
            Api.GetPointNameRefListVariableRequest r => new Api.GetPointNameRefListVariableResult
            {
                Value = { Variable<Api.PointName[]>(r.Name).Select(static name => name.Clone()) }
            },
            Api.SetCollectionObjectRefListVariableRequest r => Changed(new Api.SetCollectionObjectRefListVariableResult(), () => _variables[r.Name] = r.Value.ToArray()),
            Api.GetCollectionObjectRefListVariableRequest r => new Api.GetCollectionObjectRefListVariableResult
            {
                Value = { Variable<Api.CollectionObjectName[]>(r.Name).Select(static name => name.Clone()) }
            },
            Api.SetCollectionObjectNameVariableRequest r => Changed(new Api.SetCollectionObjectNameVariableResult(), () => _variables[r.Name] = r.Value),
            Api.GetCollectionObjectNameVariableRequest r => new Api.GetCollectionObjectNameVariableResult { Value = Variable<Api.CollectionObjectName>(r.Name).Clone() },
            _ => throw new InvalidOperationException("The sweep sent a request the fake does not expect.")
        };
    }

    private IEnumerable<(Api.PointName Name, double[] Position)> Group(Api.CollectionObjectName group) =>
        _points.Where(point => point.Name.CollectionName == group.CollectionName && point.Name.GroupName == group.ObjectName);

    // The two patterns the model knows: everything, and one exact name.
    private IEnumerable<(string? Collection, string? Name, Api.ObjectType Type)> Selected(string collection, string pattern) =>
        _objects.Keys.Where(key => key.Collection == collection && (pattern == "*" || key.Name == pattern));

    private static (string?, string?, Api.ObjectType) Key(Api.CollectionObjectName name) => (name.CollectionName, name.ObjectName, name.ObjectType);

    private static double[] Components(Api.Vector vector) => [vector.X, vector.Y, vector.Z];

    private static Api.Vector Vector(double x, double y, double z) => new() { X = x, Y = y, Z = z };

    private static Api.Vector Column(Api.Transform transform, int column) =>
        Vector(transform.Values[column], transform.Values[4 + column], transform.Values[8 + column]);

    private static Api.GetPointCoordinateResult Coordinates(double[] position) => new()
    {
        VectorRepresentation = Vector(position[0], position[1], position[2]),
        XValue = position[0],
        YValue = position[1],
        ZValue = position[2]
    };

    // The plane through the first three points, so the sweep's own residual check has to find a fourth
    // or fifth point that is off it.
    private static Api.GetPlanePropertiesResult Plane(double[][] points)
    {
        var (a, b) = (Difference(points[1], points[0]), Difference(points[2], points[0]));
        double[] normal = [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
        var length = Math.Sqrt(normal.Sum(static value => value * value));
        normal = [.. normal.Select(value => value / length)];
        return new()
        {
            NormalDirection = Vector(normal[0], normal[1], normal[2]),
            PointOnPlane = Vector(points[0][0], points[0][1], points[0][2]),
            DParameter = normal.Zip(points[0], static (left, right) => left * right).Sum()
        };
    }

    private static double[] Difference(double[] left, double[] right) => [.. left.Zip(right, static (x, y) => x - y)];

    public override TResponse BlockingUnaryCall<TRequest, TResponse>(Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request) =>
        throw new NotSupportedException();

    public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(
        Method<TRequest, TResponse> method, string? host, CallOptions options, TRequest request) => throw new NotSupportedException();

    public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(
        Method<TRequest, TResponse> method, string? host, CallOptions options) => throw new NotSupportedException();

    public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(
        Method<TRequest, TResponse> method, string? host, CallOptions options) => throw new NotSupportedException();
}
