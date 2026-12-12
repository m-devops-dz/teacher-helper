using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

public partial class App : Application
{
    const string MutexName = @"Local\TeacherHelper.Teacher";
    const string ShowEventName = @"Local\TeacherHelper.Teacher.Show";
    const string RestartArg = "--restart";

    Mutex? _mutex;
    TeacherTray? _tray;

    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(int processId);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Log.Init(Path.Combine(AppPaths.RoamingDir, "teacher.log"));

        // Installer helper (no window).
        if (e.Args.Length >= 1 && e.Args[0] == "--register-autostart")
        {
            Autostart.Set(true);
            Shutdown();
            return;
        }

        // Installer helper (no window): the teacher's public key into the class.json written next to the setup.
        if (e.Args.Length >= 2 && e.Args[0] == "--write-class-key")
        {
            TeacherKey.AddToClassFiles(e.Args[1]);
            Shutdown();
            return;
        }

        bool restarted = e.Args.Contains(RestartArg);
        if (!TakeInstance(waitForOld: restarted))
        {
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("Unhandled UI error", args.Exception);
            args.Handled = true;
        };

        var controller = new TeacherController(Dispatcher);
        Exit += (_, _) => controller.Shutdown(); // never leave ffmpeg capturing the screen
        try
        {
            // Restarted: the old copy may still be letting go of the port for a moment.
            controller.Start(portWait: restarted ? TimeSpan.FromSeconds(15) : TimeSpan.Zero);
        }
        catch (SocketException ex)
        {
            Log.Error("Server could not start", ex);
            Dialogs.Warn(L.T("تعذر فتح المنفذ {0}. ربما برنامج الأستاذ يعمل على حساب آخر.\n\n{1}", Ports.Control, ex.Message));
        }

        Log.Info("Teacher app started");
        var window = new MainWindow(controller);
        MainWindow = window;

        _tray = new TeacherTray();
        _tray.OpenRequested += window.ShowDashboard;
        _tray.ExitRequested += () => window.RequestExit();
        _tray.ShareToggled += window.ToggleShareFromTray;
        _tray.IsSharing = () => window.IsSharing;
        _tray.RestartRequested +=() => window.RequestExit(restart: true);
        window.HiddenToTray += _tray.ShowHiddenHint;
        window.Closed += (_, _) =>
        {
            _tray.Dispose();
            if (window.RestartRequested) StartAgain();
            Shutdown();
        };
        controller.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(TeacherController.CountText)) _tray.SetStatus(controller.CountText);
        };
        controller.StudentFilesReceived += (item, dir, saved) =>
        {
            var names = string.Join(L.T("، "), saved.Take(3).Select(Path.GetFileName));
            if (saved.Count > 3) names += $" (+{saved.Count - 3})";
            _tray.ShowBalloon(L.T("ملفات من {0}:\n{1}", item.DisplayName, names), () =>
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true }); } catch { }
            });
        };
        _tray.SetStatus(controller.CountText);
        SessionEnding += (_, _) =>
        {
            controller.SaveQuizNow();
            _tray.Dispose();
        };
        WatchShowRequests(window);
        window.Show();
    }

    /// <summary>
    /// One teacher program per Windows session. Started again (desktop shortcut while it sits in the tray):
    /// bring the running dashboard to the front instead of a "already running" message.
    /// </summary>
    bool TakeInstance(bool waitForOld)
    {
        _mutex = new Mutex(true, MutexName, out bool first);
        if (first) return true;
        if (waitForOld)
        {
            try
            {
                if (_mutex.WaitOne(TimeSpan.FromSeconds(20))) return true;
            }
            catch (AbandonedMutexException)
            {
                return true; // the old process ended without releasing it: ours now
            }
        }
        try
        {
            using var show = EventWaitHandle.OpenExisting(ShowEventName);
            AllowSetForegroundWindow(-1); // ASFW_ANY: let the running copy take the foreground
            show.Set();
        }
        catch (Exception ex)
        {
            Log.Error("Could not reach the running teacher program", ex);
        }
        return false;
    }

    void WatchShowRequests(MainWindow window)
    {
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var thread = new Thread(() =>
        {
            while (show.WaitOne())
                Dispatcher.BeginInvoke(new Action(window.ShowDashboard));
        }) { IsBackground = true, Name = "show-requests" };
        thread.Start();
    }

    /// <summary>
    /// The new copy waits for this one to leave (port, mutex) before starting. Started through the shell so it
    /// inherits none of our handles: with UseShellExecute = false it got a copy of our listening socket, kept port
    /// 47701 taken after we left, and could not open it itself ("only one usage of each socket address").
    /// </summary>
    static void StartAgain()
    {
        try
        {
            Log.Info("Restarting the teacher program");
            Process.Start(new ProcessStartInfo(Assembly.GetEntryAssembly()!.Location, RestartArg) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("Restart failed", ex);
        }
    }
}
