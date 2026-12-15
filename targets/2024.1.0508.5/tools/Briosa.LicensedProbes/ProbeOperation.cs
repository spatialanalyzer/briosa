using System.Collections.Frozen;
using System.Globalization;
using Briosa.Server.Services;
using Briosa.Worker.Control;
using Google.Protobuf;
using Grpc.Core;

namespace Briosa.LicensedProbes;

/// <summary>
/// Binds one public RPC to its shipped command builder. The same request drives
/// the public path (generated client) and the worker path (shipped builder plus
/// an explicit variant), so both paths start from identical inputs.
/// </summary>
internal abstract class ProbeOperation
{
    protected ProbeOperation(string fullyQualifiedMethod, bool isDestructive)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullyQualifiedMethod);
        FullyQualifiedMethod = fullyQualifiedMethod;
        IsDestructive = isDestructive;
    }

    public string FullyQualifiedMethod { get; }

    // Carried from the shipped descriptor's risk flags.
    public bool IsDestructive { get; }

    public abstract WorkerMpCommand Build(IMessage request);

    public abstract Task<ProbeOutcome> InvokePublicAsync(CallInvoker invoker, IMessage request, CallOptions options);

    public abstract IReadOnlyDictionary<string, string> ObserveWorker(IMessage request, IReadOnlyList<WorkerMpOutputValue> outputs);

    /// <summary>
    /// The value-free observations of a worker result whose MP succeeded while at least one
    /// output was not retrieved. Empty unless the operation asks for them.
    /// </summary>
    public virtual IReadOnlyDictionary<string, string> ObserveUnretrievedWorker(IMessage request, IReadOnlyList<WorkerMpOutputValue> outputs) =>
        ProbeOutcome.EmptyObservations;
}

internal sealed class ProbeOperation<TRequest, TResult> : ProbeOperation
    where TRequest : class, IMessage<TRequest>
    where TResult : class, IMessage<TResult>, new()
{
    // Every field path the typed result declares ("angle", "alignment.rms_deviation"): the only
    // output names the server may report for this operation (#402).
    private static readonly FrozenSet<string> ResultFields = DeclaredFields.Of(new TResult().Descriptor);

    // The names this operation's output rows may have.
    private readonly IReadOnlySet<string> _outputNames;
    private readonly Func<TRequest, WorkerMpCommand> _build;
    private readonly Func<CallInvoker, TRequest, CallOptions, AsyncUnaryCall<TResult>> _call;
    private readonly Func<TResult, MpExecutionDetails?> _execution;
    private readonly Func<TRequest, TResult, IReadOnlyDictionary<string, string>>? _observePublic;
    private readonly Func<TRequest, IReadOnlyList<WorkerMpOutputValue>, IReadOnlyDictionary<string, string>>? _observeWorker;
    private readonly Func<TRequest, IReadOnlyList<WorkerMpOutputValue>, IReadOnlyDictionary<string, string>>? _observeUnretrievedWorker;

    public ProbeOperation(
        string fullyQualifiedMethod,
        bool isDestructive,
        Func<TRequest, WorkerMpCommand> build,
        Func<CallInvoker, TRequest, CallOptions, AsyncUnaryCall<TResult>> call,
        Func<TResult, MpExecutionDetails?> execution,
        Func<TRequest, TResult, IReadOnlyDictionary<string, string>>? observePublic = null,
        Func<TRequest, IReadOnlyList<WorkerMpOutputValue>, IReadOnlyDictionary<string, string>>? observeWorker = null,
        Func<TRequest, IReadOnlyList<WorkerMpOutputValue>, IReadOnlyDictionary<string, string>>? observeUnretrievedWorker = null,
        IReadOnlyList<string>? outputNames = null)
        : base(fullyQualifiedMethod, isDestructive)
    {
        // Rows of a nested result field are named without their path, so such an operation
        // supplies its own contract's names.
        _outputNames = outputNames?.ToFrozenSet(StringComparer.Ordinal) ?? ResultFields;
        _build = build ?? throw new ArgumentNullException(nameof(build));
        _call = call ?? throw new ArgumentNullException(nameof(call));
        _execution = execution ?? throw new ArgumentNullException(nameof(execution));
        _observePublic = observePublic;
        _observeWorker = observeWorker;
        _observeUnretrievedWorker = observeUnretrievedWorker;
    }

    public override WorkerMpCommand Build(IMessage request) => _build(Typed(request));

    public override async Task<ProbeOutcome> InvokePublicAsync(CallInvoker invoker, IMessage request, CallOptions options)
    {
        ArgumentNullException.ThrowIfNull(invoker);
        var typed = Typed(request);
        try
        {
            using var call = _call(invoker, typed, options);
            var result = await call.ResponseAsync.ConfigureAwait(false);
            // The received message's own serialized size (#402); measuring it reads nothing else.
            return PublicOutcomes.FromSuccess(_execution(result), ObservePublic(typed, result), _outputNames) with
            {
                Size = ResponseSize.FromPublicMessage(result.CalculateSize())
            };
        }
        catch (RpcException exception)
        {
            return PublicOutcomes.FromRpcException(exception, _outputNames);
        }
    }

    /// <summary>The value-free observations of one successful public result.</summary>
    internal IReadOnlyDictionary<string, string> ObservePublic(TRequest request, TResult result) =>
        Observe(() => _observePublic?.Invoke(request, result));

    public override IReadOnlyDictionary<string, string> ObserveWorker(IMessage request, IReadOnlyList<WorkerMpOutputValue> outputs) =>
        Observe(() => _observeWorker?.Invoke(Typed(request), outputs));

    public override IReadOnlyDictionary<string, string> ObserveUnretrievedWorker(IMessage request, IReadOnlyList<WorkerMpOutputValue> outputs) =>
        Observe(() => _observeUnretrievedWorker?.Invoke(Typed(request), outputs));

    private static TRequest Typed(IMessage request) =>
        request as TRequest ?? throw new ArgumentException("The request does not match the probe operation.", nameof(request));

    // Observation code reads typed outputs; a contradictory shape is recorded, never thrown.
    private static IReadOnlyDictionary<string, string> Observe(Func<IReadOnlyDictionary<string, string>?> observe)
    {
        try
        {
            return observe() ?? ProbeOutcome.EmptyObservations;
        }
        catch (InvalidOperationException)
        {
            return Observations.Of(("observation", "unreadable-output-shape"));
        }
        catch (ArgumentException)
        {
            return Observations.Of(("observation", "unreadable-output-shape"));
        }
    }
}

/// <summary>The field paths a protobuf message declares, through its nested messages.</summary>
internal static class DeclaredFields
{
    private const int MaximumDepth = 4;

    public static FrozenSet<string> Of(Google.Protobuf.Reflection.MessageDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var paths = new HashSet<string>(StringComparer.Ordinal);
        Add(descriptor, string.Empty, 0, paths);
        return paths.ToFrozenSet(StringComparer.Ordinal);
    }

    private static void Add(Google.Protobuf.Reflection.MessageDescriptor descriptor, string prefix, int depth, HashSet<string> paths)
    {
        foreach (var field in descriptor.Fields.InDeclarationOrder())
        {
            var path = prefix + field.Name;
            paths.Add(path);
            if (depth + 1 < MaximumDepth && field.FieldType == Google.Protobuf.Reflection.FieldType.Message && !field.IsMap)
            {
                Add(field.MessageType, path + ".", depth + 1, paths);
            }
        }
    }
}

/// <summary>Builds deterministic structural observation maps.</summary>
internal static class Observations
{
    public static IReadOnlyDictionary<string, string> Of(params (string Key, string Value)[] entries)
    {
        var map = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in entries)
        {
            map[key] = value;
        }

        return map;
    }

    public static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);

    public static string Flag(bool value) => value ? "true" : "false";

    // A comparison with the fixture that an observer could not make: the step's hypotheses are
    // then not evaluated.
    public const string FixtureComparison = "fixture_comparison";

    public const string Inconclusive = "inconclusive";

    public static bool IsInconclusive(IReadOnlyDictionary<string, string> observations) =>
        observations.TryGetValue(FixtureComparison, out var value) && string.Equals(value, Inconclusive, StringComparison.Ordinal);
}

/// <summary>Classifies public RPC results without retaining values or raw exception text.</summary>
internal static class PublicOutcomes
{
    public const string ErrorTrailerName = "briosa-operation-error-bin";

    /// <summary>
    /// A successful public result. Output names are kept only when <paramref name="declaredFields"/>
    /// declares them; without that list every name is withheld.
    /// </summary>
    public static ProbeOutcome FromSuccess(MpExecutionDetails? execution, IReadOnlyDictionary<string, string> observations,
        IReadOnlySet<string>? declaredFields = null)
    {
        // A partial success (MP code 4) is a completed success; its code is recorded. Null is
        // kept for a reply without execution details.
        if (execution is null)
        {
            return ProbeOutcome.Unknown("grpc:OK", "success-without-succeeded-execution");
        }

        // Any other state on OK is a malformed success: indeterminate, so the run stops without
        // replay. Its state is kept as a name this build defines (otherwise withheld) and its MP
        // code as a number; nothing is observed from its outputs.
        if (execution.State is not (MpExecutionState.Succeeded or MpExecutionState.PartialSuccess))
        {
            return ProbeOutcome.Unknown("grpc:OK", "success-without-succeeded-execution") with
            {
                MpResultCode = execution.HasMpResultCode ? execution.MpResultCode : null,
                ExecutionState = ExternalValues.EnumName(execution.State)
            };
        }

        return FromExecution(ProbeOutcomeKind.Succeeded, "grpc:OK", execution, null, null, null, observations, declaredFields);
    }

    public static ProbeOutcome FromRpcException(RpcException exception, IReadOnlySet<string>? declaredFields = null)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var transport = "grpc:" + ExternalValues.EnumName(exception.StatusCode);
        var trailer = exception.Trailers.FirstOrDefault(entry => entry.Key == ErrorTrailerName);
        OperationError? error = null;
        if (trailer is not null)
        {
            try
            {
                error = OperationError.Parser.ParseFrom(trailer.ValueBytes);
            }
            catch (InvalidProtocolBufferException)
            {
            }
        }

        if (error is null)
        {
            // Without a typed disposition the outcome cannot be classified safely.
            return ProbeOutcome.Unknown(transport, "untyped-rpc-failure");
        }

        // Every enum from the trailer reaches the record only as a name this build defines.
        var kind = Classify(error);
        return FromExecution(
            kind, transport, error.MpExecution, error.DiagnosticCode, ExternalValues.EnumName(error.Kind),
            ExternalValues.EnumName(error.ExecutionDisposition), ProbeOutcome.EmptyObservations, declaredFields) with
        {
            RecoveryGuidance = ExternalValues.EnumName(error.RecoveryGuidance),
            // A result, or one of its outputs, that the worker could not encode (#399, #402):
            // its size is unknown, so it is never reported as a measurement.
            Size = ResponseSize.FromPublicError(error)
        };
    }

    internal static ProbeOutcomeKind Classify(OperationError error)
    {
        ArgumentNullException.ThrowIfNull(error);

        // Only a disposition this build recognizes can establish completion; any other is
        // indeterminate, so the session stops without replay.
        if (!Enum.IsDefined(error.ExecutionDisposition) ||
            error.ExecutionDisposition == ExecutionDisposition.StartedOutcomeUnknown ||
            error.ExecutionDisposition == ExecutionDisposition.Unspecified)
        {
            return ProbeOutcomeKind.Indeterminate;
        }

        if (error.ExecutionDisposition == ExecutionDisposition.NotStarted)
        {
            return error.Kind == OperationFailureKind.SdkArgumentRejected
                ? ProbeOutcomeKind.ArgumentRejected
                : ProbeOutcomeKind.NotStarted;
        }

        // The shipped server reports ExecuteStepRejected and MpResultRetrievalFailure
        // as StartedOutcomeUnknown (handled above). If a Completed disposition ever
        // carried them, their kinds are still completion-unknown, so no step accepts
        // them and the session stops without replay.
        return error.Kind switch
        {
            OperationFailureKind.SdkArgumentRejected => ProbeOutcomeKind.ArgumentRejected,
            OperationFailureKind.ExecuteStepRejected => ProbeOutcomeKind.ExecuteStepRejected,
            OperationFailureKind.MpFailure => ProbeOutcomeKind.MpFailed,
            OperationFailureKind.MpResultRetrievalFailure => ProbeOutcomeKind.MpResultUnavailable,
            OperationFailureKind.OutputRetrievalFailure => ProbeOutcomeKind.OutputRetrievalFailed,
            // Completed only when an output getter threw after MP success.
            OperationFailureKind.SdkCallFaulted => ProbeOutcomeKind.OutputRetrievalFailed,
            _ => ProbeOutcomeKind.Indeterminate
        };
    }

    private static ProbeOutcome FromExecution(
        ProbeOutcomeKind kind,
        string transport,
        MpExecutionDetails? execution,
        string? diagnosticCode,
        string? failureKind,
        string? disposition,
        IReadOnlyDictionary<string, string> observations,
        IReadOnlySet<string>? declaredFields)
    {
        bool? executeStepReturned = execution?.State switch
        {
            MpExecutionState.ArgumentRejected => null,
            MpExecutionState.ExecuteStepRejected => false,
            MpExecutionState.Succeeded or MpExecutionState.PartialSuccess or MpExecutionState.Failed or
                MpExecutionState.ResultUnavailable => true,
            _ => null
        };
        bool? mpResultRetrieved = execution?.State switch
        {
            MpExecutionState.Succeeded or MpExecutionState.PartialSuccess or MpExecutionState.Failed => true,
            MpExecutionState.ResultUnavailable => false,
            _ => null
        };
        // Field names come from the server: only a field the operation's result declares reaches a
        // record; any other name, however well formed, is withheld.
        var outputs = execution is null
            ? []
            : execution.OutputRetrievals
                .Select(output => new OutputObservation(
                    declaredFields is not null && declaredFields.Contains(output.FieldName) ? ExternalValues.FieldName(output.FieldName) : ExternalValues.Withheld,
                    output.State == OutputRetrievalState.Retrieved))
                .ToList();
        return new ProbeOutcome(
            kind,
            transport,
            executeStepReturned,
            mpResultRetrieved,
            execution is { HasMpResultCode: true } ? execution.MpResultCode : null,
            outputs,
            ExternalValues.DiagnosticCode(SafeCode.OrNull(diagnosticCode) ?? (diagnosticCode is null ? null : ExternalValues.Withheld)),
            failureKind,
            disposition,
            observations)
        {
            ExecutionState = execution is null ? null : ExternalValues.EnumName(execution.State)
        };
    }
}

/// <summary>
/// Records the worker's execution disposition and raw output retrieval outcome.
/// A refused getter stays a worker output failure here, even if the public
/// GetRelationshipAssociatedData mapper can return the other outputs. Probes
/// 47 and 56 record list observations separately from this classification.
/// </summary>
internal static class WorkerOutcomes
{
    /// <summary>The outcome of one plan step's worker response, observed by the step's operation.</summary>
    public static ProbeOutcome FromStep(WorkerExecutionResponse response, ProbeStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return FromResponse(response, outputs => step.Operation.ObserveWorker(step.Request, outputs),
            step.Command.OperationId, [.. step.Command.OutputArguments.Select(static output => output.Name)],
            outputs => step.Operation.ObserveUnretrievedWorker(step.Request, outputs));
    }

    public static ProbeOutcome FromResponse(
        WorkerExecutionResponse response,
        Func<IReadOnlyList<WorkerMpOutputValue>, IReadOnlyDictionary<string, string>> observe,
        string operationId,
        IReadOnlyCollection<string>? expectedOutputs = null,
        Func<IReadOnlyList<WorkerMpOutputValue>, IReadOnlyDictionary<string, string>>? observeUnretrieved = null)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(observe);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        if (response.Status != WorkerExecutionResponseStatus.Completed || response.Execution is null)
        {
            return new ProbeOutcome(ProbeOutcomeKind.NotStarted, "worker:unavailable", null, null, null, [],
                External(response.DiagnosticCode), null, "NotStarted", ProbeOutcome.EmptyObservations);
        }

        var execution = response.Execution;
        var outputs = execution.OutputValues
            .Select(output => new OutputObservation(OutputName(output.Name, expectedOutputs), output.Retrieved))
            .ToList();
        var kind = execution switch
        {
            WorkerArgumentsRejected => ProbeOutcomeKind.ArgumentRejected,
            WorkerExecuteRejected => ProbeOutcomeKind.ExecuteStepRejected,
            WorkerMpResultUnavailable => ProbeOutcomeKind.MpResultUnavailable,
            WorkerMpOutputsUnavailable => ProbeOutcomeKind.OutputRetrievalFailed,
            WorkerSdkCallFaulted { Phase: WorkerSdkCallPhase.BeforeExecute } => ProbeOutcomeKind.NotStarted,
            WorkerSdkCallFaulted { Phase: WorkerSdkCallPhase.OutputGetter } => ProbeOutcomeKind.OutputRetrievalFailed,
            WorkerSdkCallFaulted => ProbeOutcomeKind.Indeterminate,
            // Code 4 is a partial success unless the server's exception list says
            // the operation left the work undone.
            WorkerMpResultAvailable { MpSucceeded: false } => ProbeOutcomeKind.MpFailed,
            WorkerMpResultAvailable { MpPartialSuccess: true } when MpPartialSuccessExceptions.ReportsFailure(operationId) =>
                ProbeOutcomeKind.MpFailed,
            WorkerMpResultAvailable when outputs.Any(output => !output.Retrieved) => ProbeOutcomeKind.OutputRetrievalFailed,
            WorkerMpResultAvailable => ProbeOutcomeKind.Succeeded,
            _ => ProbeOutcomeKind.Indeterminate
        };
        // A result whose outputs were not all retrieved is observed only for an operation that
        // asks for it, and only when the worker delivered its per-output states.
        var observations = kind switch
        {
            ProbeOutcomeKind.Succeeded => observe(execution.OutputValues),
            ProbeOutcomeKind.OutputRetrievalFailed when observeUnretrieved is not null && execution.OutputValues.Count > 0 =>
                observeUnretrieved(execution.OutputValues),
            _ => ProbeOutcome.EmptyObservations
        };
        return new ProbeOutcome(
            kind,
            "worker:completed",
            execution is WorkerArgumentsRejected or WorkerSdkCallFaulted { Phase: WorkerSdkCallPhase.BeforeExecute }
                ? null
                : execution.ExecuteStepReturned,
            execution.ExecuteStepReturned ? execution.MpResultRetrieved : null,
            execution.MpResultCode,
            outputs,
            External(execution.DiagnosticCode),
            null,
            DispositionOf(kind),
            observations);
    }

    // Output names come back from the worker: only a name the command asked for, in the MP
    // label shape, reaches a record.
    internal static string OutputName(string? name, IReadOnlyCollection<string>? expected) =>
        name is { Length: > 0 and <= 128 } &&
        name.All(static c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '(' or ')' or '?' or '\'' or '.' or ',' or '-' or '/' or '_') &&
        (expected is null || expected.Contains(name, StringComparer.Ordinal))
            ? name
            : ExternalValues.Withheld;

    // The worker's codes are external values: only a listed code reaches a record.
    private static string? External(string? code) =>
        ExternalValues.DiagnosticCode(SafeCode.OrNull(code) ?? (code is null ? null : ExternalValues.Withheld));

    // Mirrors the shipped server's GrpcOperationOutcomeMapper: a rejected argument
    // or an SDK fault before ExecuteStep never started; ExecuteStep false after the
    // setters, a missing MP result after ExecuteStep true, or an SDK fault in either
    // call leaves completion unknown; an MP code means completed.
    internal static string DispositionOf(ProbeOutcomeKind kind) => kind switch
    {
        ProbeOutcomeKind.ArgumentRejected or ProbeOutcomeKind.NotStarted => "NotStarted",
        ProbeOutcomeKind.Succeeded or ProbeOutcomeKind.MpFailed or ProbeOutcomeKind.OutputRetrievalFailed => "Completed",
        _ => ProbeOutcome.StartedOutcomeUnknown
    };
}
