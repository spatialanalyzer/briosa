using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using Briosa.Worker.Control;

namespace Briosa.Server.Tests;

/// <summary>
/// Runs a dispatched command through the production worker's SDK adapter, the build of
/// <c>Briosa.Worker</c> copied beside these tests, against a managed recorder of the SDK call
/// surface. The adapter is built with its constructor for an injected call surface, so no COM
/// server is activated. The recorder accepts every setter and refuses <c>ExecuteStep</c>, so
/// the record is the exact MP step and setter data the worker would send, and nothing runs.
/// </summary>
internal static class ProductionWorkerAdapterRecorder
{
    private static readonly Lazy<(Type Calls, Type Adapter, MethodInfo Execute)> Adapter = new(Load);

    /// <summary>The SDK calls in order, each rendered with its exact arguments.</summary>
    public static IReadOnlyList<string> Record(WorkerMpCommand command)
    {
        var (calls, adapterType, execute) = Adapter.Value;
        var proxy = DispatchProxy.Create(calls, typeof(SdkCallRecorder));
        var adapter = (IDisposable)Activator.CreateInstance(
            adapterType, BindingFlags.Instance | BindingFlags.NonPublic, null, [proxy], CultureInfo.InvariantCulture)!;
        using (adapter)
        {
            execute.Invoke(adapter, [command]);
        }

        return ((SdkCallRecorder)proxy).Calls;
    }

    /// <summary>
    /// Runs the command through the same production adapter against a scripted managed SDK.
    /// Every setter and <c>ExecuteStep</c> return true, <c>GetMPStepResult</c> returns the
    /// scripted MP code, and each output getter answers as its script says. Returns the
    /// adapter's own result and the SDK calls it made, in order.
    /// </summary>
    public static (WorkerMpExecutionResult Result, IReadOnlyList<string> Calls) Execute(
        WorkerMpCommand command, SdkScript script)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(script);
        var unscripted = command.OutputArguments.Select(static output => output.Name)
            .Where(name => !script.Getters.ContainsKey(name) &&
                script.MethodGetters.Keys.All(key => !string.Equals(key.Label, name, StringComparison.Ordinal)))
            .ToList();
        if (unscripted.Count > 0)
        {
            throw new InvalidOperationException($"No getter script for: {string.Join(", ", unscripted)}.");
        }

        var (calls, adapterType, execute) = Adapter.Value;
        var proxy = DispatchProxy.Create(calls, typeof(ScriptedSdkCalls));
        var sdk = (ScriptedSdkCalls)proxy;
        sdk.Script = script;
        var adapter = (IDisposable)Activator.CreateInstance(
            adapterType, BindingFlags.Instance | BindingFlags.NonPublic, null, [proxy], CultureInfo.InvariantCulture)!;
        using (adapter)
        {
            return ((WorkerMpExecutionResult)execute.Invoke(adapter, [command])!, sdk.Calls);
        }
    }

    private static (Type, Type, MethodInfo) Load()
    {
        var worker = Assembly.LoadFrom(
            Path.Combine(AppContext.BaseDirectory, "worker-under-test", "Briosa.Worker.dll"));
        var calls = worker.GetType("Briosa.Worker.Sdk.ISpatialAnalyzerSdkCalls", throwOnError: true)!;
        var adapter = worker.GetType("Briosa.Worker.Sdk.SpatialAnalyzerSdkAdapter", throwOnError: true)!;
        var execute = adapter.GetMethod("Execute", [typeof(WorkerMpCommand)])
            ?? throw new InvalidOperationException("The production adapter has no Execute(WorkerMpCommand).");
        return (calls, adapter, execute);
    }
}

/// <summary>Records each SDK call with its arguments; setters succeed and ExecuteStep is refused.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Performance", "CA1515:Consider making public types internal",
    Justification = "DispatchProxy creates its derived proxy type in another assembly.")]
public class SdkCallRecorder : DispatchProxy
{
    private readonly List<string> _calls = [];

    internal IReadOnlyList<string> Calls => _calls;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        if (string.Equals(targetMethod.Name, nameof(IDisposable.Dispose), StringComparison.Ordinal))
        {
            return null;
        }

        _calls.Add(string.Create(CultureInfo.InvariantCulture,
            $"{targetMethod.Name}({string.Join(", ", (args ?? []).Select(Render))})"));
        if (targetMethod.ReturnType == typeof(void))
        {
            return null;
        }

        if (targetMethod.ReturnType == typeof(bool))
        {
            return targetMethod.Name.StartsWith("Set", StringComparison.Ordinal);
        }

        return targetMethod.ReturnType.IsValueType ? Activator.CreateInstance(targetMethod.ReturnType) : null;
    }

    internal static string Render(object? value) => value switch
    {
        null => "null",
        VariantWrapper wrapper => Render(wrapper.WrappedObject),
        string text => $"\"{text}\"",
        bool flag => flag ? "true" : "false",
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        IEnumerable items => $"[{string.Join(", ", items.Cast<object?>().Select(Render))}]",
        _ => value.ToString() ?? string.Empty
    };
}

/// <summary>What the scripted SDK answers: one MP result code and one answer per output getter.</summary>
internal sealed class SdkScript
{
    public int MpResultCode { get; init; } = 2;

    /// <summary>
    /// When true, a reference-list setter returns true only for a <see cref="VariantWrapper"/>
    /// that holds at least one entry. It refuses a wrapper around an empty array, the refusal
    /// the licensed sessions recorded for a list of no items, and an array that is not wrapped.
    /// When false, every setter returns true.
    /// </summary>
    public bool ReferenceListSettersRefuseEmptyOrBareArrays { get; init; }

    /// <summary>What each reference-list setter received, in call order. The scripted SDK fills it.</summary>
    public List<SdkReferenceListSetterCall> ReferenceListSetterCalls { get; } = [];

    /// <summary>The answer of each output getter, by the exact MP argument label it is asked for.</summary>
    public Dictionary<string, SdkGetter> Getters { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The answer of one exact SDK getter method for one label. An entry here wins over
    /// <see cref="Getters"/>, so two getters can answer differently for the same output.
    /// A label scripted only here faults every getter method it does not name.
    /// </summary>
    public Dictionary<(string Method, string Label), SdkGetter> MethodGetters { get; } = [];
}

/// <summary>One reference-list setter call as the scripted SDK received it.</summary>
internal sealed record SdkReferenceListSetterCall(
    string Method, string Label, bool InVariantWrapper, int Entries, bool Accepted);

/// <summary>One output getter's answer.</summary>
internal sealed record SdkGetter
{
    private SdkGetter()
    {
    }

    public bool Returns { get; private init; }

    public bool ReplacesBuffer { get; private init; }

    /// <summary>What the getter puts in the caller's buffers, in the order they follow the label.</summary>
    public IReadOnlyList<object?> Buffers { get; private init; } = [];

    public Exception? Fault { get; private init; }

    /// <summary>The getter returns false and leaves the caller's buffer as it was.</summary>
    public static SdkGetter Refuses { get; } = new();

    /// <summary>The getter returns true and leaves the caller's buffer as it was.</summary>
    public static SdkGetter LeavesBuffer { get; } = new() { Returns = true };

    /// <summary>The getter returns true and puts <paramref name="value"/> in the caller's buffer.</summary>
    public static SdkGetter Delivers(object? value) => DeliversBuffers(value);

    /// <summary>The getter returns true and fills each of the caller's buffers, in order.</summary>
    public static SdkGetter DeliversBuffers(params object?[] values) =>
        new() { Returns = true, ReplacesBuffer = true, Buffers = values };

    /// <summary>The getter returns true with a list of these strings, as a COM array of variants.</summary>
    public static SdkGetter DeliversList(params string[] entries) => Delivers(entries.Cast<object>().ToArray());

    /// <summary>The getter throws.</summary>
    public static SdkGetter Throws(Exception fault) => new() { Fault = fault };
}

/// <summary>Answers each SDK call from an <see cref="SdkScript"/> and records the calls.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Performance", "CA1515:Consider making public types internal",
    Justification = "DispatchProxy creates its derived proxy type in another assembly.")]
public class ScriptedSdkCalls : DispatchProxy
{
    private readonly List<string> _calls = [];

    internal SdkScript Script { get; set; } = new();

    internal IReadOnlyList<string> Calls => _calls;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        args ??= [];
        var name = targetMethod.Name;
        if (string.Equals(name, nameof(IDisposable.Dispose), StringComparison.Ordinal))
        {
            return null;
        }

        if (string.Equals(name, "GetMPStepResult", StringComparison.Ordinal))
        {
            _calls.Add("GetMPStepResult()");
            args[0] = Script.MpResultCode;
            return true;
        }

        if (name.StartsWith("Get", StringComparison.Ordinal))
        {
            // Only the label is recorded: the other arguments are the caller's buffers.
            var label = (string)args[0]!;
            _calls.Add($"{name}(\"{label}\")");
            var getter = Script.MethodGetters.TryGetValue((name, label), out var exact) ? exact : Script.Getters[label];
            if (getter.Fault is { } fault)
            {
                throw fault;
            }

            if (getter.ReplacesBuffer)
            {
                for (var index = 0; index < getter.Buffers.Count; index++)
                {
                    args[index + 1] = getter.Buffers[index];
                }
            }

            return getter.Returns;
        }

        _calls.Add(string.Create(CultureInfo.InvariantCulture,
            $"{name}({string.Join(", ", args.Select(SdkCallRecorder.Render))})"));
        if (name.StartsWith("Set", StringComparison.Ordinal) && name.EndsWith("RefListArg", StringComparison.Ordinal))
        {
            var wrapper = args[1] as VariantWrapper;
            var entries = ((wrapper is null ? args[1] : wrapper.WrappedObject) as Array)?.Length ?? 0;
            var accepted = !Script.ReferenceListSettersRefuseEmptyOrBareArrays || (wrapper is not null && entries > 0);
            Script.ReferenceListSetterCalls.Add(new(name, (string)args[0]!, wrapper is not null, entries, accepted));
            return accepted;
        }

        return targetMethod.ReturnType == typeof(bool) ? true : null;
    }
}
