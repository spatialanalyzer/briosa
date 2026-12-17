using Briosa.Server.Workers;
using Briosa.Worker.Control;

namespace Briosa.Server.Tests;

/// <summary>
/// Takes each command across the real private control frame, runs it through the production
/// worker adapter against the scripted SDK, and returns the adapter's result across the same
/// frame, as the supervisor receives it.
/// </summary>
internal sealed class ScriptedAdapterWorker(SdkScript script) : IWorkerCommandExecutor
{
    public List<WorkerMpCommand> Commands { get; } = [];

    public List<IReadOnlyList<string>> SdkCalls { get; } = [];

    // Each execution result as it arrived on the host's side of the control frame.
    public List<WorkerMpExecutionResult> Results { get; } = [];

    public Task<WorkerExecutionOutcome> ExecuteAsync(WorkerMpCommand command, CancellationToken cancellationToken = default)
    {
        var correlationId = Guid.NewGuid();
        var received = RoundTrip(WorkerControlMessage.Execute(correlationId, command)).Command
            ?? throw new InvalidOperationException("The frame carried no command.");
        Commands.Add(received);

        var (result, calls) = ProductionWorkerAdapterRecorder.Execute(received, script);
        SdkCalls.Add(calls);

        var response = RoundTrip(WorkerControlMessage.ExecutionResult(correlationId, new(
            WorkerExecutionResponseStatus.Completed, result,
            new(WorkerConnectionState.Disconnected, WorkerExecutionReadinessState.Unverified,
                null, 0, 1, "test", DateTimeOffset.UnixEpoch),
            result.DiagnosticCode))).ExecutionResponse
            ?? throw new InvalidOperationException("The frame carried no execution response.");
        Results.Add(response.Execution ?? throw new InvalidOperationException("The response carried no execution."));
        return Task.FromResult(WorkerExecutionOutcome.FromWorkerResponse(response, 1, correlationId));
    }

    private static WorkerControlMessage RoundTrip(WorkerControlMessage message)
    {
        using var stream = new MemoryStream();
        using var channel = new WorkerControlChannel(stream);
        channel.Send(message);
        stream.Position = 0;
        return channel.Receive();
    }
}
