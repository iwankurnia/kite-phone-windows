// KiteOS Phone for Windows: the one portable exe.
//
//   KitePhone.exe              the Phone window (starts the resident instance, or shows its window)
//   KitePhone.exe --tray       the resident instance in the notification area only (sign-in, CLI, Start shortcuts)
//   KitePhone.exe <command>    the CLI (KiteOS phonectl): talks to the resident instance over its pipe
//
// The resident instance is KiteOS's kite-phoned + the shell's phone parts: the agent, the pipe (its D-Bus name),
// the tray icon and flyout (taskbar pill + Quick settings), app frames, toasts, and the Phone window.
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using KitePhone.Agent;
using KitePhone.Core;
using KitePhone.UI;
using KitePhone.Win;

namespace KitePhone;

public static class Program
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SetCurrentProcessExplicitAppUserModelID(string appId);

    [STAThread]
    public static int Main(string[] args)
    {
        // CI draws the launch splash off screen (build.ps1): not a command for people
        if (args.Length >= 2 && args[0] == "--splash-preview")
            return LaunchSplash.Preview(args[1], args.Length > 2 ? args[2] : "");
        var resident = args.Length == 0 || (args.Length == 1 && args[0] is "--tray");
        if (!resident)
            return Cli.Run(args);

        var trayOnly = args.Length == 1;
        using var single = new Mutex(true, @"Local\" + Paths.PipeName, out var first);
        if (!first)
        {
            // already running: a plain start shows its window (KiteOS: activating org.kiteos.Phone)
            return trayOnly ? 0 : Cli.Run(["show"]);
        }
        Directory.CreateDirectory(Paths.Home);
        // the Phone window and the tray group under the "KiteOS Phone" Start shortcut (toasts use the same id)
        SetCurrentProcessExplicitAppUserModelID(Paths.AppId);
        return RunResident(trayOnly);
    }

    static int RunResident(bool trayOnly)
    {
        // KiteOS sessions.SOFTWARE_GL_DRIVERS: some VMs draw GPU windows badly; also lets window captures work
        if (Environment.GetEnvironmentVariable("KITE_PHONE_SOFTWARE_RENDER") == "1")
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
#pragma warning disable WPF0001 // Fluent theme (ThemeMode) is marked experimental in .NET 10
        var app = new Application
        {
            ThemeMode = ThemeMode.System,
            ShutdownMode = ShutdownMode.OnExplicitShutdown,
        };
#pragma warning restore WPF0001
        UI.TouchScroll.Enable();
        app.DispatcherUnhandledException += (_, e) =>
        {
            // a tray app keeps running: write it down and carry on
            Log("unhandled: " + e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log("fatal: " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log("task: " + e.Exception);
            e.SetObserved();
        };

        PhoneAgent? agent = null;
        PipeServer? pipe = null;
        Tray? tray = null;
        ClipboardHost? clipboard = null;
        PowerInfo? power = null;
        PhoneWindow? window = null;

        void ShowPhone()
        {
            if (agent is null)
                return;
            window ??= new PhoneWindow(agent);
            if (!window.IsVisible)
                window.Show();
            if (window.WindowState == WindowState.Minimized)
                window.WindowState = WindowState.Normal;
            window.Activate();
        }

        app.Startup += (_, _) =>
        {
            var links = new ShellLinks();
            links.EnsureAppShortcut();
            var notifier = new Notifier(links);
            clipboard = new ClipboardHost();
            power = new PowerInfo();
            agent = new PhoneAgent(new AppFrames(), links, notifier, clipboard, power, new Autostart());
            pipe = new PipeServer(agent, notifier);
            pipe.ShowRequested += ShowPhone;
            pipe.QuitRequested += () => app.Shutdown(0);
            if (!pipe.Start())
            {
                // another instance owns the pipe (it started between our mutex check and now): leave it be
                Log("pipe busy: another KiteOS Phone runs");
                app.Shutdown(0);
                return;
            }
            tray = new Tray(agent, ShowPhone);
            tray.Show();
            agent.Start();
            if (!trayOnly)
                ShowPhone();
        };

        app.Exit += (_, _) =>
        {
            // KiteOS agent exit: DISCONNECTED, launchers hidden, extras and adb stopped
            try { agent?.Stop(); } catch (Exception e) { Log("stop: " + e); }
            pipe?.Dispose();
            tray?.Hide();
            clipboard?.Stop();
            power?.Dispose();
        };

        return app.Run();
    }

    static readonly object LogLock = new();

    static void Log(string text)
    {
        try
        {
            lock (LogLock)
            {
                Directory.CreateDirectory(Paths.Home);
                File.AppendAllText(Paths.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}");
            }
        }
        catch (IOException) { }
    }
}
