using System.IO;
using System.Net.Sockets;
using System.Windows;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

public partial class App : Application
{
    Mutex? _mutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Log.Init(Path.Combine(AppPaths.RoamingDir, "teacher.log"));

        // Installer helpers (no window).
        if (e.Args.Length >= 3 && e.Args[0] == "--configure-sunshine")
        {
            Shutdown(Sunshine.Configure(e.Args[1], e.Args[2]));
            return;
        }
        if (e.Args.Length >= 1 && e.Args[0] == "--register-autostart")
        {
            Autostart.Set(true);
            Shutdown();
            return;
        }

        _mutex = new Mutex(true, @"Local\TeacherHelper.Teacher", out bool first);
        if (!first)
        {
            Dialogs.Info("برنامج الأستاذ يعمل بالفعل.");
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("Unhandled UI error", args.Exception);
            args.Handled = true;
        };

        var controller = new TeacherController(Dispatcher);
        try
        {
            controller.Start();
        }
        catch (SocketException ex)
        {
            Log.Error("Server could not start", ex);
            Dialogs.Warn($"تعذر فتح المنفذ {Ports.Control}. ربما برنامج الأستاذ يعمل على حساب آخر.\n\n{ex.Message}");
        }

        Log.Info("Teacher app started");
        MainWindow = new MainWindow(controller);
        MainWindow.Show();
    }
}
