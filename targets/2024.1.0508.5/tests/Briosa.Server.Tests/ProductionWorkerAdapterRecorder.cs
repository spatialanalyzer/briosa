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

    private static string Render(object? value) => value switch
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
