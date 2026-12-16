using System.Diagnostics.CodeAnalysis;
using Grpc.Core;

namespace Briosa.LicensedProbes;

/// <summary>
/// The fixed, noninteractive Silent regression sweep over the public gRPC API (#619).
/// </summary>
/// <remarks>
/// <para>
/// This is only the semantic core. The caller owns everything around it: the approval, the SA and
/// server processes, the identity, readiness and admission checks (<see cref="RequiredMethods"/>),
/// SA Interaction Mode before and after, and the disposable blank job in its default units with the
/// identity working frame. The channel behind the invoker must have no retry or hedging policy.
/// </para>
/// <para>
/// Each run draws new scratch names, sends one bounded call at a time, sends no call twice, and stops
/// at the first problem. It deletes nothing and does not restore the active collection: the job it
/// ran in must be discarded.
/// </para>
/// </remarks>
internal static class SilentRegressionSweep
{
    /// <summary>The longest deadline a single call may have.</summary>
    public static readonly TimeSpan MaximumCallTimeout = TimeSpan.FromMinutes(2);

    /// <summary>The fixed steps, in the order in which they run and are reported.</summary>
    public static IReadOnlyList<SilentRegressionStep> Steps => SilentRegressionPlan.Steps;

    /// <summary>Every public method the sweep calls. All must be admitted before it starts.</summary>
    public static IReadOnlyList<string> RequiredMethods { get; } =
        [.. SilentRegressionPlan.Steps.Select(static step => step.FullyQualifiedMethod).Distinct(StringComparer.Ordinal)];

    /// <summary>Runs the whole plan once, up to the first problem.</summary>
    /// <param name="invoker">An invoker for the connected server that the caller has checked.</param>
    /// <param name="callTimeout">The deadline of each single call.</param>
    /// <param name="stopRequested">Asked before every call. True, or an exception, sends nothing more.</param>
    /// <param name="progress">Told when each step starts and how it ended. An exception sends nothing more.</param>
    /// <param name="cancellationToken">
    /// Cancelling it during a call leaves that call's outcome unknown; it does not cancel the MP.
    /// </param>
    /// <returns>The report. After the argument checks, every ending is reported here and none is thrown.</returns>
    public static Task<SilentRegressionReport> RunAsync(
        CallInvoker invoker,
        TimeSpan callTimeout,
        Func<bool>? stopRequested = null,
        Action<SilentRegressionRecord>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invoker);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(callTimeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(callTimeout, MaximumCallTimeout);
        return RunPlanAsync(new SilentRegressionCaller(invoker, callTimeout, stopRequested, cancellationToken), progress);
    }

    private static async Task<SilentRegressionReport> RunPlanAsync(
        SilentRegressionCaller caller, Action<SilentRegressionRecord>? progress)
    {
        var state = new SilentRegressionState();
        var records = Steps.Select(static step => new SilentRegressionRecord(step, SilentRegressionDecision.NotReached)).ToArray();
        for (var index = 0; index < records.Length; index++)
        {
            var told = Tell(progress, records[index] with { Decision = SilentRegressionDecision.Started });
            var decision = told
                ? await DecideAsync(SilentRegressionPlan.Checks[index], caller, state).ConfigureAwait(false)
                : SilentRegressionDecision.ProgressSinkFailed;
            records[index] = records[index] with { Decision = decision };

            // A failed sink is not told again, and it never hides how a step ended.
            told = told && Tell(progress, records[index]);
            if (decision != SilentRegressionDecision.Accepted)
            {
                return Report(decision, records);
            }

            if (!told)
            {
                return Report(SilentRegressionDecision.ProgressSinkFailed, records);
            }
        }

        // A stop raised during the last call still has to be seen: it is not a passing sweep.
        return Report(caller.StopDecision() ?? SilentRegressionDecision.Accepted, records);
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "A call that ended without a typed answer has an unknown outcome, and its message is never kept.")]
    private static async Task<SilentRegressionDecision> DecideAsync(
        SilentRegressionCheck check, SilentRegressionCaller caller, SilentRegressionState state)
    {
        try
        {
            await check.RunAsync(caller, state).ConfigureAwait(false);
            return SilentRegressionDecision.Accepted;
        }
        catch (SilentRegressionStopException stop)
        {
            return stop.Decision;
        }
        catch (Exception)
        {
            return SilentRegressionDecision.OutcomeUnknown;
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "A sink that cannot record stops the sweep, and its message is never kept.")]
    private static bool Tell(Action<SilentRegressionRecord>? progress, SilentRegressionRecord record)
    {
        try
        {
            progress?.Invoke(record);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static SilentRegressionReport Report(SilentRegressionDecision decision, IReadOnlyList<SilentRegressionRecord> records) =>
        new(ProbeTarget.SpatialAnalyzerTarget, decision, records);
}
