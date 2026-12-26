using System.Windows;
using ScreenTrail.Shared.Logging;
using ScreenTrail.UI.Gallery;
using ScreenTrail.UI.Shell;
using ScreenTrail.UI.Theme;

namespace ScreenTrail.UI;

/// <summary>
/// Entry point for both of the UI's lives: the CI screenshot harnesses, and the application.
///
/// Disposable because the application owns the live shell, which owns the pipe, the tray icon and the
/// pill. WPF calls <see cref="OnExit"/> on a clean shutdown; <see cref="Dispose"/> is what makes that
/// promise good when something else tears the process down first.
/// </summary>
public partial class App : Application, IDisposable
{
    private Shell.LiveShell? _live;

    private Shell.SingleInstance? _instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Review findings C-T6 and D-10: the app's identity to Windows, before any window or toast, the same
        // one the Start menu shortcut carries.
        Tray.WindowsToasts.Identify();
        ToolTipTiming.Apply();

        Shell.StartAtLogin.MigrateLegacyValue();

        // ST-011: a crash leaves a stack-only report in the local queue when the technician opted in.
        // Then the process ends itself (A-08), before the runtime would write the exception's message to
        // the Application event log; Windows Error Reporting is told to take no heap and show nothing.
        Platform.Lifecycle.ProcessEnd.Install(Report);
        DispatcherUnhandledException += (_, args) => Platform.Lifecycle.ProcessEnd.End(args.Exception, Report);

        // Before a window, a tray icon or a pipe. The service verifies the file this process started
        // from, and .NET will load somebody else's code into a genuine signed process if the environment
        // asks, so an attacker needs no forged binary, only our real one launched with a startup hook
        // set. The process being hijacked is ours, so it is ours to refuse (ST-012, 2026-09-19 review).
        //
        // The second line, not the first: a startup hook runs before this does, so the project builds
        // with StartupHookSupport off and the runtime loads none. This still refuses the variables being
        // set, and the profiler ones, which only packaging can fully close (ADR-0003, ST-112).
        //
        // The installer's build refuses, signed or not (B-02), and so does any signed build. A development
        // build carries on: this is how a profiler is attached.
        if (Core.Ipc.RunningHonestly.WhyNotToStart(Core.Ipc.RunningHonestly.IsDevelopment(BuildKind.Installer, Platform.Ipc.Signing.IsDevelopmentBuild)) is { } refusal)
        {
            _ = MessageBox.Show(refusal, "ScreenTrail", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(4);
            return;
        }

        // The screenshot harness (CI's renders of the shell, the gallery, the note pane and the pill) is
        // compiled out of the installer's build (K6): an installed UI started with one of its switches is
        // the application, never a sample window drawn from fixture files.
#if SCREENTRAIL_INSTALLER
        var harness = false;
#else
        var args = e.Args;
        var screenshotIndex = Array.IndexOf(args, "--screenshot");
        var directory = screenshotIndex >= 0 && screenshotIndex + 1 < args.Length ? args[screenshotIndex + 1] : null;
        var harness = Array.IndexOf(args, "--gallery") >= 0 || Array.IndexOf(args, "--note") >= 0 || directory is not null;
#endif

        // ST-112, INV-6: the same check the service makes. An elevated UI (Run as administrator, or a
        // restart by Restart Manager from another program's elevated installer) opens links in an elevated
        // browser and is not the technician's; another user's is not either. Refused and recorded in the
        // Application log before it reads a setting, registers for restart or touches the pipe. A person who
        // started it is told in one box (ST-183), and closing the box ends the process: nothing else has
        // been started by then. The screenshot harnesses are not the application: CI starts them, where nobody
        // could close a box.
        if (!harness)
        {
            var unfit = Core.Lifecycle.StartGuard.Decide(Platform.Lifecycle.StartFactsReader.Read());
            if (unfit != Core.Lifecycle.StartRefusal.None)
            {
                _ = Platform.Lifecycle.RefusalEventLog.Write(unfit, ui: true);
                if (Core.Lifecycle.UiStart.RefusalToSay(unfit, e.Args) is { } said)
                {
                    _ = MessageBox.Show(said, "ScreenTrail", MessageBoxButton.OK, MessageBoxImage.Information);
                }

                Shutdown(0);
                return;
            }
        }

        // Dark for the screenshot harnesses below, which set each theme they draw. The application takes
        // the technician's Settings, Appearance choice (ST-070), Windows' app mode until they choose, read
        // before any window opens so nothing is drawn dark and repainted; it no longer loads the dark
        // dictionary first and then its own (review finding D-28). High contrast always wins: Apply
        // substitutes it, so every caller gets that rather than only this one, and FollowSystem keeps it
        // true if Windows switches while the app is running, as it keeps a System choice on Windows' app mode.
        if (harness)
        {
            ThemeManager.Apply(AppTheme.Dark, Resources);
        }
        else
        {
            ThemeManager.Follow(new Core.Shell.ShellPreferencesStore(Core.Shell.ShellPreferencesStore.DefaultPath).Load().Appearance, Resources);
            ThemeManager.FollowTextSize(Resources);
        }

        ThemeManager.FollowSystem(Resources);

#if !SCREENTRAIL_INSTALLER
        Window window;
        if (Array.IndexOf(args, "--gallery") >= 0)
        {
            window = new GalleryWindow(directory);
        }
        else if (Array.IndexOf(args, "--hud") >= 0 && directory is not null)
        {
            // ST-072's variants. Each pill is its own window, so there is no host window to hang the
            // render off, and the first version hung a 1x1 Window's ContentRendered, which never fires
            // on a window with no Content. The job sat there for twenty minutes before CI killed it.
            //
            // Driven from the dispatcher instead, with shutdown held open explicitly because nothing is
            // shown until the first pill appears and OnLastWindowClose would end the app between them.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = Dispatcher.InvokeAsync(
                async () =>
                {
                    try
                    {
                        await Hud.HudPreview.CaptureAsync(directory);
                    }
                    catch (Exception error)
                    {
                        // Printed and non-zero rather than hung: a render that cannot finish should say so
                        // in seconds, which is the whole difference between a failing check and a wasted
                        // twenty-minute job.
                        Console.Error.WriteLine(error);
                        Environment.ExitCode = 1;
                    }

                    Shutdown();
                },
                System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            return;
        }
        else if (Array.IndexOf(args, "--note") >= 0)
        {
            // ST-074's pane, rendered against a fixture in every state and theme. Same trick as the shell.
            window = new Review.NotePreviewWindow(directory);
        }
        else if (directory is not null)
        {
            // The shell renders itself the same way the gallery does when asked. RenderTargetBitmap draws
            // offscreen, so this works on a hosted runner with no interactive desktop, which is what makes
            // a XAML shell checkable at all without a machine to look at. It catches what writing XAML
            // blind actually gets wrong: a missing resource key, a style on the wrong target type, a
            // binding to a property that is not there.
            window = new ShellWindow(directory);
        }
        else
#endif
        {
            // The application (ST-085). Everything above this line is a screenshot harness; this is the
            // only path that connects to the capture service, and until it existed the UI process was a
            // set of windows rendering literals with INV-4 enforced by nothing (weaknesses P0-2).
            //
            // The start at sign-in stays in the tray rather than opening a window. A technician's first session
            // of the day begins by focusing a remote-support tool, not by opening us, and the pill and the tray
            // icon are the whole interface until there is a draft to review. A start from Start opens it.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;

            // Review findings D-02 and D-03: one copy per user and session. A second start asks the running one
            // for its window when it was asked for one (from Start, say), and exits; two copies made two tray
            // icons and two pills. A start at sign-in or by Restart Manager says --background and stays in
            // the tray; any other start opens the window.
            // Review finding C-I7: the installer starts the UI at every sign-in from the machine's Run key; a
            // technician who turned "Start UI at login" off is not started, and nothing shows.
            if (Core.Lifecycle.UiStart.StaysOutAtSignIn(e.Args, new Core.Shell.ShellPreferencesStore(Core.Shell.ShellPreferencesStore.DefaultPath).Load().StartAtSignIn))
            {
                Shutdown(0);
                return;
            }

            var opensWindow = Core.Lifecycle.UiStart.OpensWindow(e.Args);
            if (Shell.SingleInstance.Take(opensWindow) is not { } instance)
            {
                Shutdown(0);
                return;
            }

            _instance = instance;

            // ST-112: registered for Restart Manager's restart, as the service is. Windows Installer, which
            // ScreenTrail's package tells to ask only programs registered for restart, otherwise asks nobody
            // while the UI runs, and the service is ended rather than asked. Another program's installer
            // that closes the UI starts it again, in the tray, as this start does. Only here: the screenshot
            // harnesses above are not the application.
            _ = Platform.Lifecycle.RestartRegistration.Register(Core.Lifecycle.UiStart.BackgroundFlag);
            _live = new Shell.LiveShell();
            _instance.OnShowAsked(_live.ShowWindow);
            _ = _live.StartAsync(opensWindow);
#if !SCREENTRAIL_INSTALLER
            return;
#endif
        }

#if !SCREENTRAIL_INSTALLER
        MainWindow = window;
        window.Show();
#endif
    }

    private static void Report(Exception crash) =>
        _ = CrashReport.Write(
            CrashReport.DefaultDirectory,
            crash,
            "ScreenTrail.UI",
            typeof(App).Assembly.GetName().Version?.ToString() ?? "0.0.0",
            CrashReport.Enabled(name => Environment.GetEnvironmentVariable(name)));

    protected override void OnExit(ExitEventArgs e)
    {
        Dispose();
        base.OnExit(e);
    }

    public void Dispose()
    {
        // Synchronous on purpose: this runs on the way out, and an async void here would let the process
        // exit with the tray icon still in the notification area: the ghost icon that only disappears
        // when the mouse passes over it.
        _live?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _live = null;
        _instance?.Dispose();
        _instance = null;
        GC.SuppressFinalize(this);
    }
}
