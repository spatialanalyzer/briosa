using System.Windows;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Briosa.ControlCenter;
using Briosa.Desktop;
using Google.Protobuf;

namespace Briosa.ControlCenter.Smoke;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--package", var package, var worker]) return PackageSmoke.RunAsync(package, worker).GetAwaiter().GetResult();
        if (args is not [var output]) return 2;
        Directory.CreateDirectory(output);
        using var store = DesktopStore.UseTestRoot(Path.Combine(output, "desktop-store"));
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        { Source = new Uri("pack://application:,,,/Briosa.ControlCenter.App;component/Theme.xaml") });
        // An isolated, nonexistent package path prevents attachment to user servers.
        using var session = new DesktopSession(Path.Combine(output, "inert-package"));
        var window = new MainWindow(session);
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -20000; window.Top = -20000;
        window.ShowActivated = false; window.ShowInTaskbar = false;
        window.Show();
        if (!((Button)window.FindName("StartButton")).IsEnabled ||
            ((TextBox)window.FindName("ApplicationVersionBox")).Text.Length != 0 ||
            ((TextBox)window.FindName("SdkVersionBox")).Text.Length != 0)
            throw new InvalidOperationException("A fresh window should offer Start server with empty fallback settings.");
        var info = new GetServerInfoResponse { ReadyForMp = true,
            Version = new() { BriosaVersion = "0.2.0-review", SpatialAnalyzerTarget = DesktopProtocol.Target, ProtocolPackage = "briosa" },
            ActivatedSdkIdentity = new() { Version = DesktopProtocol.Target, Source = RuntimeIdentityEvidenceSource.RuntimeVerification, MatchState = RuntimeIdentityMatchState.ExactMatch },
            ConnectedSpatialAnalyzerIdentity = new() { Version = DesktopProtocol.Target, Source = RuntimeIdentityEvidenceSource.RuntimeVerification, MatchState = RuntimeIdentityMatchState.ExactMatch },
            LifecycleBounds = new() { StartupWithLaunchMilliseconds = 100_000, HostGracefulShutdown = new() { FiniteMilliseconds = 105_000 } },
            ConfiguredSpatialAnalyzerInteractionMode = ConfiguredSpatialAnalyzerInteractionMode.Silent };
        var sdk = new SpatialAnalyzerSdkLifecycleState { ReadyForMp = true, SdkState = SpatialAnalyzerSdkState.Ready,
            SdkGeneration = 1, ConnectionState = SpatialAnalyzerConnectionState.Connected,
            ExecutionReadinessState = SpatialAnalyzerExecutionReadinessState.ExecutionReady,
            RecoveryState = SpatialAnalyzerSdkRecoveryState.NotRequired };
        var reply = new DesktopReply { Instance = DesktopProtocol.NewInstance(), Target = DesktopProtocol.Target,
            Endpoint = "http://127.0.0.1:50051", HostState = "Running", CanManage = true,
            ServerInfoJson = JsonFormatter.Default.Format(info), SdkStateJson = JsonFormatter.Default.Format(sdk),
            ApplicationStateJson = JsonFormatter.Default.Format(new SpatialAnalyzerLifecycleState { ApplicationState = SpatialAnalyzerApplicationState.Running,
                Ownership = SpatialAnalyzerOwnership.External }) };
        var state = DesktopState.FromReply(reply);
        if (DesktopStopWait.For(state.Info) != TimeSpan.FromSeconds(110))
            throw new InvalidOperationException("The stop wait did not follow the published host shutdown bound.");
        var stoppedSdk = new SpatialAnalyzerSdkLifecycleState { SdkState = SpatialAnalyzerSdkState.Stopped };
        window.Render(state with { Ready = false, Sdk = stoppedSdk, Info = new GetServerInfoResponse() });
        if (!((Button)window.FindName("StartSdkButton")).IsEnabled)
            throw new InvalidOperationException("Start SDK should be available without version evidence.");
        stoppedSdk.SdkState = SpatialAnalyzerSdkState.Running;
        stoppedSdk.ConnectionState = SpatialAnalyzerConnectionState.Disconnected;
        stoppedSdk.RecoveryState = SpatialAnalyzerSdkRecoveryState.NotRequired;
        window.Render(state with { Ready = false, Sdk = stoppedSdk, Info = new GetServerInfoResponse() });
        if (!((Button)window.FindName("ConnectButton")).IsEnabled)
            throw new InvalidOperationException("Connect should be available before version evidence is read.");
        window.Render(state);
        if (((TextBlock)window.FindName("HeadingText")).Text != "Ready for commands")
            throw new InvalidOperationException("Runtime verification should display Ready for commands.");
        var stop = (Button)window.FindName("StopButton");
        if (!stop.IsEnabled || new ButtonAutomationPeer(stop).GetName().Length == 0) throw new InvalidOperationException("Owned stop control is inaccessible.");
        BrandTheme.ApplyPreference(app, "light");
        CheckTheme(app, "light");
        Save(window, Path.Combine(output, "overview.png"), 1140, 800, 1);
        var brand = (Image)window.FindName("BrandImage");
        if (brand.ActualWidth < 170 || AutomationProperties.GetName(brand) != "Briosa Control Center")
            throw new InvalidOperationException("The header logo is below its 170 px minimum or lacks its accessible name.");
        BrandTheme.ApplyPreference(app, "dark");
        CheckTheme(app, "dark");
        Save(window, Path.Combine(output, "overview-dark.png"), 1140, 800, 1);
        var rejectedInfo = info.Clone();
        rejectedInfo.ReadyForMp = false;
        rejectedInfo.ConnectedSpatialAnalyzerIdentity = new() { Version = "2026.1.0529.7",
            Source = RuntimeIdentityEvidenceSource.OperatorAttestation, MatchState = RuntimeIdentityMatchState.Mismatch };
        var rejectedSdk = sdk.Clone();
        rejectedSdk.ReadyForMp = false;
        rejectedSdk.SdkState = SpatialAnalyzerSdkState.Running;
        rejectedSdk.SdkGeneration = 2;
        rejectedSdk.ExecutionReadinessState = SpatialAnalyzerExecutionReadinessState.Unverified;
        rejectedSdk.LastIncident = new() { SdkGeneration = 1, ExecutionDisposition = ExecutionDisposition.StartedOutcomeUnknown };
        window.Render(DesktopState.FromReply(reply with { ServerInfoJson = JsonFormatter.Default.Format(rejectedInfo),
            SdkStateJson = JsonFormatter.Default.Format(rejectedSdk) }));
        var guidance = ((TextBlock)window.FindName("GuidanceText")).Text;
        if (!guidance.Contains("relaunch Control Center from the corrected environment", StringComparison.Ordinal) ||
            !guidance.Contains("An earlier command may have run.", StringComparison.Ordinal))
            throw new InvalidOperationException("The current fallback guidance and earlier outcome warning must both be visible.");
        Save(window, Path.Combine(output, "identity-recovery.png"), 1140, 800, 1);
        rejectedInfo.ActivatedSdkIdentity = rejectedInfo.ConnectedSpatialAnalyzerIdentity;
        rejectedInfo.ConnectedSpatialAnalyzerIdentity = new() { Source = RuntimeIdentityEvidenceSource.Unavailable,
            MatchState = RuntimeIdentityMatchState.Unavailable };
        rejectedSdk.ConnectionState = SpatialAnalyzerConnectionState.Disconnected;
        rejectedSdk.LastIncident = null;
        window.Render(DesktopState.FromReply(reply with { ServerInfoJson = JsonFormatter.Default.Format(rejectedInfo),
            SdkStateJson = JsonFormatter.Default.Format(rejectedSdk) }));
        guidance = ((TextBlock)window.FindName("GuidanceText")).Text;
        if (!guidance.Contains("activated SDK fallback", StringComparison.Ordinal) ||
            !guidance.Contains("relaunch Control Center from the corrected environment", StringComparison.Ordinal) ||
            ((Button)window.FindName("ConnectButton")).IsEnabled)
            throw new InvalidOperationException("A stale SDK fallback must show its recovery steps and block Connect.");
        Save(window, Path.Combine(output, "sdk-identity-recovery.png"), 1140, 800, 1);
        window.Render(state.Unavailable());
        if (stop.IsEnabled) throw new InvalidOperationException("Stale status enabled management.");
        Save(window, Path.Combine(output, "stale-150-percent.png"), 800, 680, 1.5);
        CheckMonitoringSetup(output, reply);
        ((ListBox)window.FindName("Navigation")).SelectedIndex = 1;
        ((DataGrid)window.FindName("ActivityGrid")).ItemsSource = new[]
        {
            new ActivityEntry(DateTimeOffset.Now, "Error", "Execution", "Command execution observation recorded.", "", "GetWorkingFrameProperties", "ExecutionDisposition: StartedOutcomeUnknown"),
            new ActivityEntry(DateTimeOffset.Now.AddMinutes(-2), "Information", "Server", "Server started.", "", "", "")
        };
        Save(window, Path.Combine(output, "activity.png"), 1000, 760, 1);
        ((ListBox)window.FindName("Navigation")).SelectedIndex = 2;
        Save(window, Path.Combine(output, "support.png"), 1000, 760, 1);
        window.Render(new DesktopState());
        ((ListBox)window.FindName("Navigation")).SelectedIndex = 3;
        var fallback = (Expander)window.FindName("ApplicationFallback");
        if (fallback.IsExpanded || !Equals(fallback.Header, "Connected SA fallback · optional"))
            throw new InvalidOperationException("Connected SA should be presented as a collapsed optional fallback.");
        fallback.IsExpanded = true;
        // Let the Fluent Expander's reveal animation finish before capturing its fields.
        var expansion = new DispatcherFrame();
        var settle = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(500) };
        settle.Tick += (_, _) => { settle.Stop(); expansion.Continue = false; };
        settle.Start();
        Dispatcher.PushFrame(expansion);
        Save(window, Path.Combine(output, "connection-setup.png"), 1140, 800, 1);
        BrandTheme.Apply(app, dark: false, highContrast: true);
        if (app.Resources["BriosaWorkspaceBrush"] is not SolidColorBrush contrast || contrast.Color != SystemColors.WindowColor)
            throw new InvalidOperationException("High contrast retained the decorative grid.");
        // Uses the current system colors, so a non-contrast session shows the black logo on a white window.
        ((ListBox)window.FindName("Navigation")).SelectedIndex = 0;
        Save(window, Path.Combine(output, "overview-high-contrast.png"), 1140, 800, 1);
        CheckLifecycleActions(Path.Combine(output, "inert-package"));
        window.Exit();
        app.Shutdown();
        Console.WriteLine("WPF layout, state gating, lifecycle action dispatch, and automation labels passed. No server or SDK was started.");
        return 0;
    }

    private static void CheckMonitoringSetup(string output, DesktopReply reply)
    {
        using var session = new DesktopSession(Path.Combine(output, "inert-package"), reply.Instance);
        var window = new MainWindow(session);
        try
        {
            var setup = (TextBlock)window.FindName("SetupStatus");
            var guidance = (TextBlock)window.FindName("GuidanceText");
            var version = (TextBox)window.FindName("VersionText");
            var managedSetupNotes = (TextBlock)window.FindName("SetupNotes");
            string[] controlNames = ["StartButton", "StopButton", "RestartButton", "StartSdkButton", "ConnectButton",
                "ReconnectButton", "StopSdkButton", "RecoverButton", "IdentityFields", "SaveSetupButton"];
            var controls = controlNames.Select(name => (FrameworkElement)window.FindName(name)).ToArray();
            var sdk = new SpatialAnalyzerSdkLifecycleState { SdkState = SpatialAnalyzerSdkState.Running,
                ConnectionState = SpatialAnalyzerConnectionState.Connected, SdkGeneration = 1 };
            var exact = new RuntimeIdentityEvidence { Version = DesktopProtocol.Target,
                Source = RuntimeIdentityEvidenceSource.RuntimeVerification, MatchState = RuntimeIdentityMatchState.ExactMatch };
            RuntimeIdentityEvidenceSource[] sources = [RuntimeIdentityEvidenceSource.Unavailable,
                RuntimeIdentityEvidenceSource.OperatorAttestation, RuntimeIdentityEvidenceSource.RuntimeVerification];
            foreach (var activatedSdk in new[] { true, false })
            foreach (var source in sources)
            {
                var evidence = source == RuntimeIdentityEvidenceSource.Unavailable
                    ? new RuntimeIdentityEvidence { Source = source, MatchState = RuntimeIdentityMatchState.Unavailable }
                    : new RuntimeIdentityEvidence { Version = "2000.1.0001.1", Source = source, MatchState = RuntimeIdentityMatchState.Mismatch };
                var info = new GetServerInfoResponse
                {
                    ActivatedSdkIdentity = activatedSdk ? evidence : exact,
                    ConnectedSpatialAnalyzerIdentity = activatedSdk ? exact : evidence
                };
                var status = reply with { ServerInfoJson = JsonFormatter.Default.Format(info), SdkStateJson = JsonFormatter.Default.Format(sdk) };
                window.Render(DesktopState.FromReply(status with { CanManage = false }));
                var identity = activatedSdk ? "activated SDK" : "connected SA";
                bool fallback = source != RuntimeIdentityEvidenceSource.RuntimeVerification;
                var remedy = fallback ? "launch configuration" : activatedSdk ? "register the matching SDK" : "first eligible instance";
                if (controls.Any(control => control.IsEnabled) ||
                    !version.IsReadOnly || !version.Text.Contains("SA target: " + DesktopProtocol.Target, StringComparison.Ordinal) ||
                    managedSetupNotes.Visibility != Visibility.Collapsed ||
                    !guidance.Text.Contains("server owner", StringComparison.OrdinalIgnoreCase) ||
                    !guidance.Text.Contains(remedy, StringComparison.OrdinalIgnoreCase) ||
                    (fallback && !guidance.Text.Contains(identity, StringComparison.OrdinalIgnoreCase)) ||
                    guidance.Text.Contains("Connection setup", StringComparison.OrdinalIgnoreCase) ||
                    !setup.Text.Contains("server owner", StringComparison.OrdinalIgnoreCase) ||
                    !setup.Text.Contains("launch configuration", StringComparison.OrdinalIgnoreCase) ||
                    setup.Text.Contains("Stop the server", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Monitoring {identity} ({evidence.MatchState}) must direct the operator to the server owner and its launch configuration. Overview: {guidance.Text} Setup: {setup.Text}");

                window.Render(DesktopState.FromReply(status with { CanManage = true }));
                if (!((Button)window.FindName("StopButton")).IsEnabled ||
                    !guidance.Text.Contains(fallback ? "Connection setup" : remedy, StringComparison.OrdinalIgnoreCase) ||
                    managedSetupNotes.Visibility != Visibility.Visible ||
                    !setup.Text.Contains("Stop the server", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Managed identity recovery must retain the enabled Stop server action and local setup guidance.");

                foreach (var unavailable in new[]
                {
                    DesktopState.FromReply(status with { CanManage = false, HostState = "Starting" }),
                    DesktopState.FromReply(status with { CanManage = false, HostState = "Stopping" }),
                    DesktopState.FromReply(status with { CanManage = false, SdkStateJson = """{"sdkState":99}""" }),
                    DesktopState.FromReply(status with { CanManage = true }).Unavailable(),
                    new DesktopState().Unavailable("Server startup failed")
                })
                {
                    window.Render(unavailable);
                    var ownership = ((TextBlock)window.FindName("OwnershipText")).Text;
                    if (ownership.Contains("until", StringComparison.OrdinalIgnoreCase) ||
                        setup.Text.Contains("Server status is unavailable", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Transitional or unrecognized status cannot predict management access.");
                    if (controls.Any(control => control.IsEnabled) ||
                        setup.Text.Contains("server owner", StringComparison.OrdinalIgnoreCase) ||
                        setup.Text.Contains("Stop the server", StringComparison.OrdinalIgnoreCase) ||
                        !setup.Text.Contains("status", StringComparison.OrdinalIgnoreCase) ||
                        ownership.Contains("Monitoring only", StringComparison.Ordinal))
                        throw new InvalidOperationException("Losing status must not turn a managed server into an external one.");
                }
            }
        }
        finally { window.Exit(); }
    }

    // Scripted private channels stand in for a server; each window acts as an operator's click would.
    private static void CheckLifecycleActions(string package)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var instance = DesktopProtocol.NewInstance();
        DesktopStore.SaveOwnership(new(instance, DesktopProtocol.NewCredential()));
        using (var session = new DesktopSession(package, instance))
        {
            var window = new MainWindow(session);
            var shown = Serve(instance, Status(instance, SpatialAnalyzerSdkState.Running, 1));
            Pump(window.ObserveAsync());
            Pump(shown);
            if (!((Button)window.FindName("ConnectButton")).IsEnabled)
                throw new InvalidOperationException("Connect should be offered for the displayed generation.");
            // Another client replaces generation 1 with generation 2 after the window displayed it.
            var replaced = Status(instance, SpatialAnalyzerSdkState.Running, 2);
            var requests = Serve(instance, replaced, replaced with { Accepted = false, Diagnostic = "sdk-generation-stale" });
            ((Button)window.FindName("ConnectButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var received = Pump(requests);
            PumpUntil(() => !window.IsBusy);
            if (received[1] is not { Action: DesktopAction.Connect, ExpectedSdkGeneration: 1 })
                throw new InvalidOperationException("Connect must carry the generation displayed when it was clicked.");
            if (((TextBlock)window.FindName("ActionText")).Text != DesktopActionFeedback.Rejected("sdk-generation-stale"))
                throw new InvalidOperationException("The stale-generation rejection was not shown.");
            window.Exit();
        }

        // Run the action handlers directly, past the operator confirmation dialog.
        foreach (var click in new[] { "Stop", "Restart", "Start SDK" })
        {
            instance = DesktopProtocol.NewInstance();
            DesktopStore.SaveOwnership(new(instance, DesktopProtocol.NewCredential()));
            using var session = new DesktopSession(package, instance);
            var window = new MainWindow(session);
            var running = Status(instance, SpatialAnalyzerSdkState.Stopped, 0);
            var poll = Serve(instance, running);
            Pump(window.ObserveAsync());
            Pump(poll);
            if (!session.State.Available || !session.State.CanManage)
                throw new InvalidOperationException("The poll must establish a managed server.");

            if (click == "Start SDK")
            {
                // Return a successful preflight, then close the action pipe without replying.
                var last = Serve(instance, running, null);
                Pump(window.RunAsync(token => session.ActAsync(DesktopAction.StartSdk, 0, token)));
                if (Pump(last)[1].Action != DesktopAction.StartSdk)
                    throw new InvalidOperationException("The action never reached the server.");
            }
            else
            {
                DesktopStore.MarkExit(instance, clean: true);
                Pump(window.RunAsync(click == "Stop" ? session.StopAsync : session.RestartAsync));
            }
            if (window.IsBusy || session.HasServer || window.Current.Available || window.Current.CanManage ||
                ((Button)window.FindName("StopButton")).IsEnabled ||
                ((TextBlock)window.FindName("ActionText")).Text != DesktopActionFeedback.Unconfirmed(false))
                throw new InvalidOperationException(click + " kept an exited server actionable or offered Refresh.");
            window.Exit();
        }

        instance = DesktopProtocol.NewInstance();
        DesktopStore.SaveOwnership(new(instance, DesktopProtocol.NewCredential()));
        using (var session = new DesktopSession(package, instance))
        {
            var window = new MainWindow(session);
            var shown = Serve(instance, Status(instance, SpatialAnalyzerSdkState.Stopped, 0));
            Pump(window.ObserveAsync());
            Pump(shown);
            if (!((Button)window.FindName("StartSdkButton")).IsEnabled)
                throw new InvalidOperationException("Start SDK should be offered by the last observation.");
            // The server exits after that poll: its pipe is gone and its registration names no live process.
            DesktopStore.Register(new(instance, Path.GetFullPath(package), Environment.ProcessId, 1));
            ((Button)window.FindName("StartSdkButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => !window.IsBusy);
            if (session.HasServer || window.Current.Heading != "Server exited" ||
                ((TextBlock)window.FindName("ActionText")).Text != DesktopActionFeedback.Unconfirmed(false))
                throw new InvalidOperationException("A lost server must end the action and release the exited instance.");
            window.Exit();
        }
    }

    private static DesktopReply Status(string instance, SpatialAnalyzerSdkState state, int generation)
    {
        var sdk = new SpatialAnalyzerSdkLifecycleState { SdkState = state, RecoveryState = SpatialAnalyzerSdkRecoveryState.NotRequired,
            ConnectionState = SpatialAnalyzerConnectionState.Disconnected };
        if (generation > 0) sdk.SdkGeneration = generation;
        return new DesktopReply { Instance = instance, Target = DesktopProtocol.Target, Endpoint = "http://127.0.0.1:50051",
            HostState = "Running", CanManage = true, ServerInfoJson = JsonFormatter.Default.Format(new GetServerInfoResponse()),
            SdkStateJson = JsonFormatter.Default.Format(sdk),
            ApplicationStateJson = JsonFormatter.Default.Format(new SpatialAnalyzerLifecycleState
            { ApplicationState = SpatialAnalyzerApplicationState.Running, Ownership = SpatialAnalyzerOwnership.External }) };
    }

    // Answers one request per reply, each on a fresh listener, then closes it.
    private static Task<DesktopRequest[]> Serve(string instance, params DesktopReply?[] replies) => Task.Run(async () =>
    {
        var requests = new DesktopRequest[replies.Length];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        for (int i = 0; i < replies.Length; i++)
        {
            await using var pipe = new NamedPipeServerStream(DesktopProtocol.PipeName(instance), PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.WaitForConnectionAsync(timeout.Token);
            requests[i] = await DesktopProtocol.ReadAsync<DesktopRequest>(pipe, timeout.Token);
            if (replies[i] is { } reply) await DesktopProtocol.WriteAsync(pipe, reply, timeout.Token);
            else DesktopStore.MarkExit(instance, clean: true);
        }
        return requests;
    });

    private static void Pump(Task task)
    {
        PumpUntil(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
    }

    private static T Pump<T>(Task<T> task)
    {
        PumpUntil(() => task.IsCompleted);
        return task.GetAwaiter().GetResult();
    }

    // Runs the dispatcher until the condition holds; a bounded test deadline, not a fixed delay.
    private static void PumpUntil(Func<bool> condition)
    {
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (deadline.Elapsed > TimeSpan.FromSeconds(30)) throw new TimeoutException("The window did not reach the expected state.");
            var frame = new DispatcherFrame();
            var tick = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
            tick.Tick += (_, _) => { tick.Stop(); frame.Continue = false; };
            tick.Start();
            Dispatcher.PushFrame(frame);
        }
    }

    // Brand v2 tokens apply unchanged (light accents use link blue because the light jaw is
    // only 3.08:1 on clean room); text keeps 4.5:1 and boundaries 3:1 in each palette.
    private static void CheckTheme(Application app, string theme)
    {
        using var tokens = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "colors.json")));
        var palette = tokens.RootElement.GetProperty("themes").GetProperty(theme);
        foreach (var (key, token) in new[] { ("ApplicationBackgroundBrush", "ground"), ("TextFillColorPrimaryBrush", "ink"),
            ("TextFillColorSecondaryBrush", "ink-2"), ("AccentFillColorDefaultBrush", theme == "dark" ? "accent" : "link") })
            if (Resolve(app, key) != (System.Windows.Media.Color)ColorConverter.ConvertFromString(palette.GetProperty(token).GetString()!))
                throw new InvalidOperationException($"{theme} {key} is not the brand's {token} token.");
        foreach (var surface in new[] { "ApplicationBackgroundBrush", "CardBackgroundFillColorDefaultBrush" })
            foreach (var text in new[] { "TextFillColorPrimaryBrush", "TextFillColorSecondaryBrush", "AccentTextFillColorPrimaryBrush", "BriosaWarningBrush" })
                CheckContrast(app, theme, text, surface, 4.5);
        foreach (var state in new[] { "", "PointerOver", "Pressed" })
        {
            CheckContrast(app, theme, "AccentButtonForeground" + state, "AccentButtonBackground" + state, 4.5);
            CheckContrast(app, theme, "ButtonForeground" + state, "ButtonBackground" + state, 4.5);
            CheckContrast(app, theme, "ButtonBorderBrush" + state, "ButtonBackground" + state, 3);
        }
        CheckContrast(app, theme, "BriosaNavigationSelectedTextColor", "BriosaNavigationSelectedColor", 4.5);
        CheckContrast(app, theme, "BriosaNavigationSelectedColor", "BriosaNavigationBrush", 3);
        CheckContrast(app, theme, "DataGridRowSelectedForegroundThemeBrush", "DataGridRowSelectedBackgroundThemeBrush", 4.5);
        CheckContrast(app, theme, "KeyboardFocusBorderColorBrush", "CardBackgroundFillColorDefaultBrush", 3);
        // The measurement grid keeps its pitch and 1-pixel lines instead of stretching with the window.
        if (app.Resources["BriosaWorkspaceBrush"] is not DrawingBrush { Stretch: Stretch.None, IsFrozen: true, Drawing: DrawingGroup grid } ||
            grid.Children.Count == 0 || !grid.Children.All(d => d is GeometryDrawing))
            throw new InvalidOperationException($"{theme} background is not an unscaled native vector grid.");
        // The header draws the brand's Control Center compact logo from its outlined SVG, never a raster.
        if (app.Resources["BriosaLogo"] is not DrawingImage { IsFrozen: true, Width: 511, Drawing: DrawingGroup logo } || !Vector(logo))
            throw new InvalidOperationException($"{theme} header logo is not the brand's vector artwork.");
        static bool Vector(DrawingGroup group) => group.Children.All(d => d is GeometryDrawing || d is DrawingGroup child && Vector(child));
    }

    private static void CheckContrast(Application app, string theme, string foreground, string background, double minimum)
    {
        static double Luminance(System.Windows.Media.Color color)
        {
            static double Channel(byte value) { var c = value / 255d; return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4); }
            return .2126 * Channel(color.R) + .7152 * Channel(color.G) + .0722 * Channel(color.B);
        }
        var a = Luminance(Resolve(app, foreground));
        var b = Luminance(Resolve(app, background));
        var contrast = (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
        if (contrast < minimum) throw new InvalidOperationException($"{theme} {foreground} on {background}: {contrast:F2}:1 is below {minimum}:1.");
    }

    private static System.Windows.Media.Color Resolve(Application app, string key) => app.Resources[key] switch
    {
        SolidColorBrush { Color.A: 255 } brush => brush.Color,
        System.Windows.Media.Color { A: 255 } color => color,
        _ => throw new InvalidOperationException($"{key} is not an opaque color.")
    };

    private static void Save(MainWindow window, string path, int width, int height, double scale)
    {
        window.Width = width; window.Height = height;
        window.Measure(new Size(width, height));
        window.Arrange(new Rect(0, 0, width, height));
        window.UpdateLayout();
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        var selected = ((ListBox)window.FindName("Navigation")).SelectedIndex;
        // This render harness deliberately places its window outside the desktop.
        // ScrollViewer's automation child projection depends on screen visibility and
        // peer caches, so check each selected page's visible control and label directly.
        var (name, expected) = selected switch
        {
            0 => ("StartButton", "Start server"),
            1 => ("SearchBox", "Search activity"),
            2 => ("VersionText", "Distribution and runtime details"),
            _ => ("ApplicationVersionBox", "Connected SA version")
        };
        var control = (FrameworkElement)window.FindName(name);
        var peer = UIElementAutomationPeer.CreatePeerForElement(control);
        if (!control.IsVisible || control.ActualWidth <= 0 || control.ActualHeight <= 0 || peer.GetName() != expected)
            throw new InvalidOperationException("The selected page control is hidden, unarranged, or missing its automation label: " + expected);
        var visual = (Visual)window.Content;
        var bitmap = new RenderTargetBitmap((int)(width * scale), (int)(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var canvas = new DrawingVisual();
        using (var drawing = canvas.RenderOpen())
        {
            drawing.DrawRectangle(SystemColors.WindowBrush, null, new Rect(0, 0, width, height));
            drawing.DrawRectangle(new VisualBrush(visual), null, new Rect(0, 0, width, height));
        }
        bitmap.Render(canvas);
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        if (pixels.Distinct().Count() < 10) throw new InvalidOperationException("The rendered window is blank.");
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
