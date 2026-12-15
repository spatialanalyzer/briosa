using System.Diagnostics;

namespace Briosa.Desktop;

public sealed class DesktopSession : IDisposable
{
    /// <summary>The owner check before an action, independent of the accepted action's own wait.</summary>
    public static readonly TimeSpan PreflightTimeout = TimeSpan.FromSeconds(10);

    private readonly string _packageDirectory;
    private Process? _ownedProcess;
    private DesktopOwnership? _ownership;
    public string? Instance { get; private set; }
    public DesktopReply? LastReply { get; private set; }
    public DesktopState State { get; private set; } = new();
    public bool HistoricalUnknownOutcome { get; private set; }
    public bool HasServer => Instance is not null;
    public event EventHandler? InstanceSelected;
    /// <summary>Lets tests add to the owned server's environment, such as a profile of their own.</summary>
    internal Action<ProcessStartInfo>? ConfigureServerLaunch { get; init; }

    public DesktopIdentitySettings ReadIdentitySettings() => DesktopStore.ReadIdentitySettings(_packageDirectory);
    public void SaveIdentitySettings(DesktopIdentitySettings settings)
    {
        if (HasServer) throw new InvalidOperationException("Stop the selected server before changing connection setup.");
        DesktopStore.SaveIdentitySettings(_packageDirectory, settings);
    }

    public DesktopSession(string packageDirectory, string? monitorInstance = null)
    {
        _packageDirectory = Path.GetFullPath(packageDirectory);
        Instance = monitorInstance ?? DesktopStore.Find(_packageDirectory)?.Instance;
        if (Instance is not null) _ownership = DesktopStore.ReadOwnership(Instance);
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (Instance is not null) throw new InvalidOperationException("A server is already selected.");
        var existing = DesktopStore.Find(_packageDirectory);
        if (existing is not null)
        {
            Instance = existing.Instance;
            _ownership = DesktopStore.ReadOwnership(Instance);
            InstanceSelected?.Invoke(this, EventArgs.Empty);
            await RefreshAsync(cancellationToken).ConfigureAwait(false);
            return;
        }
        await LaunchAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task LaunchAsync(CancellationToken cancellationToken)
    {
        var identitySettings = ReadIdentitySettings();
        Instance = DesktopProtocol.NewInstance();
        _ownership = new(Instance, DesktopProtocol.NewCredential());
        DesktopStore.SaveOwnership(_ownership);
        InstanceSelected?.Invoke(this, EventArgs.Empty);
        var start = new ProcessStartInfo(Path.Combine(_packageDirectory, "Briosa.Server.exe"))
        {
            WorkingDirectory = _packageDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        start.Environment[DesktopProtocol.ModeVariable] = "Owned";
        start.Environment[DesktopProtocol.InstanceVariable] = Instance;
        start.Environment[DesktopProtocol.CredentialVariable] = _ownership.Credential;
        identitySettings.ApplyTo(start);
        ConfigureServerLaunch?.Invoke(start);
        try
        {
            _ownedProcess = Process.Start(start) ?? throw new IOException("Server launch failed.");
            await WaitForOwnedStartupAsync(() => _ownedProcess.HasExited, ObserveStartupAsync, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            // Never terminate a possibly running server because the UI stopped waiting.
            if (_ownedProcess is null || _ownedProcess.HasExited)
            {
                // The owned process's exit code says why it refused to start; Refresh has nothing left to observe.
                State = State.StartupFailed(_ownedProcess?.ExitCode);
                ForgetStoppedServer();
            }
            else State = State.Unavailable("Server startup failed");
            throw;
        }
    }

    internal static async Task WaitForOwnedStartupAsync(
        Func<bool> hasExited, Func<CancellationToken, Task<bool>> observe, CancellationToken cancellationToken,
        TimeProvider? timeProvider = null)
    {
        var clock = timeProvider ?? TimeProvider.System;
        var budget = TimeSpan.FromSeconds(20);
        var started = clock.GetTimestamp();
        using var deadline = new CancellationTokenSource(budget, clock);
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        // A delayed timer callback must not extend the budget or admit a late status reply.
        bool Waiting() => !startup.IsCancellationRequested && clock.GetElapsedTime(started) < budget;

        while (Waiting())
        {
            if (hasExited()) throw new IOException("Server exited during startup.");
            try
            {
                if (await observe(startup.Token).ConfigureAwait(false) && Waiting()) return;
            }
            // A pipe connect can time out before its shorter cancellation timer runs.
            // Only repeat the read-only status check, on this process and this startup budget.
            catch (Exception exception) when (exception is IOException or OperationCanceledException or TimeoutException) { }
            if (!Waiting()) break;
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(150), clock, startup.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (startup.IsCancellationRequested) { break; }
        }
        // Caller cancellation is distinct from a refusal or a server still alive at the deadline.
        cancellationToken.ThrowIfCancellationRequested();
        if (hasExited()) throw new IOException("Server exited during startup.");
        throw new TimeoutException("Server startup did not complete within the observation budget.");
    }

    private async Task<bool> ObserveStartupAsync(CancellationToken cancellationToken)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        attempt.CancelAfter(TimeSpan.FromMilliseconds(750));
        await RefreshAsync(attempt.Token).ConfigureAwait(false);
        return State.Available;
    }

    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        if (Instance is null) return;
        try
        {
            var reply = await DesktopProtocol.SendAsync(new(Instance, Credential: _ownership?.Credential), cancellationToken).ConfigureAwait(false);
            LastReply = reply;
            State = DesktopState.FromReply(reply);
            HistoricalUnknownOutcome |= State.OutcomeUnknown;
        }
        catch
        {
            State = State.Unavailable();
            var exit = DesktopStore.ReadExit(Instance);
            if (exit is { Clean: false }) State = State.Exited(exit.Clean, exit.ExitCode);
            throw;
        }
    }

    /// <summary>
    /// Sends one lifecycle action for the SDK generation the operator reviewed when choosing it.
    /// </summary>
    public async Task ActAsync(DesktopAction action, int reviewedSdkGeneration, CancellationToken cancellationToken)
    {
        if (Instance is null || _ownership is null) throw new InvalidOperationException("This server is monitored only.");
        // Refresh the owner proof under its own short bound, so a server that exited after the last
        // observation cannot hold the action open. The refresh never replaces the reviewed generation:
        // the server checks it again, so a generation another client started meanwhile is rejected as stale.
        using (var preflight = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            preflight.CancelAfter(PreflightTimeout);
            await RefreshAsync(preflight.Token).ConfigureAwait(false);
        }
        if (!State.Available || !State.CanManage) throw new InvalidOperationException("Server management is unavailable.");
        DesktopReply reply;
        try
        {
            reply = await DesktopProtocol.SendAsync(new(Instance, action, _ownership.Credential,
                reviewedSdkGeneration), cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // The last successful observation preceded the failed exchange.
            State = State.Unavailable();
            throw;
        }
        LastReply = reply;
        State = DesktopState.FromReply(reply);
        HistoricalUnknownOutcome |= State.OutcomeUnknown;
        if (!reply.Accepted) throw new DesktopActionRejectedException(reply.Diagnostic);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (Instance is null) return;
        // The selected instance's own registration names its process, even when another server
        // from the same package registered more recently.
        _ownedProcess ??= DesktopStore.OpenServer(Instance, _packageDirectory);
        if (_ownedProcess is null)
        {
            State = State.Unavailable();
            throw new InvalidOperationException("The exact owned process could not be established.");
        }
        await ActAsync(DesktopAction.StopServer, State.Sdk?.SdkGeneration ?? 0, cancellationToken).ConfigureAwait(false);
        // The acknowledgement describes the running host just before shutdown.
        // Keep the selection, but disable actions even if the exit wait expires.
        State = State.Unavailable();
        // The observation starts after the accepted reply, sized from the host bound it carries.
        await DesktopStopWait.ObserveAsync(_ownedProcess.WaitForExitAsync,
            DesktopStopWait.For(State.Info), cancellationToken).ConfigureAwait(false);
        ForgetStoppedServer();
        State = new();
    }

    public async Task RestartAsync(CancellationToken cancellationToken)
    {
        await StopAsync(cancellationToken).ConfigureAwait(false);
        // Launch the replacement this restart promised. Attaching to another live server from the
        // same package would manage a server the operator did not choose.
        await LaunchAsync(cancellationToken).ConfigureAwait(false);
    }

    public bool ReconcileExit()
    {
        // An owned process's own exit code is authoritative; otherwise the server's exit record is
        // read. A record from an earlier server carries only Clean.
        bool exited = _ownedProcess?.HasExited == true;
        bool? clean = null;
        int? exitCode = null;
        if (exited)
        {
            // A process reopened by ID can be known dead after Windows has released its exit code.
            try { exitCode = _ownedProcess!.ExitCode; }
            catch (InvalidOperationException) { }
            if (exitCode is not null) clean = exitCode == 0;
        }
        if (exitCode is null && Instance is not null && (exited || !State.Available))
        {
            var registration = DesktopStore.ReadRegistration(Instance);
            var exit = DesktopStore.ReadExit(Instance);
            exited = exited || exit is not null || registration is not null && !DesktopStore.IsAlive(registration);
            clean = exit?.Clean;
            exitCode = exit?.ExitCode;
        }
        if (exited)
        {
            ForgetStoppedServer();
            State = State.Exited(clean, exitCode);
            return true;
        }
        return false;
    }

    private void ForgetStoppedServer()
    {
        if (Instance is not null) DesktopStore.RemoveOwnership(Instance);
        _ownedProcess?.Dispose();
        _ownedProcess = null;
        Instance = null;
        _ownership = null;
    }

    public void Dispose() => _ownedProcess?.Dispose();
}
