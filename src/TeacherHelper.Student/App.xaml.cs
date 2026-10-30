using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// Student agent: no main window, only a tray icon. Executes the teacher's commands
/// (lock, show teacher screen, clean desktop, pair) and reports its state back.
/// </summary>
public partial class App : Application
{
    Mutex? _mutex;
    ClassFile _class = null!;
    StudentConfig _config = null!;
    LocalState _state = null!;
    TeacherLink _link = null!;
    LockScreen _lockScreen = null!;
    MoonlightController _moonlight = null!;
    TrayIcon _tray = null!;
    readonly DispatcherTimer _autoUnlockTimer = new() { Interval = TimeSpan.FromSeconds(10) };

    bool _locked;
    LockPayload _lockInfo = new("تابع مع الأستاذ", 64, null);
    DateTime? _disconnectedSince = DateTime.Now;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _mutex = new Mutex(true, @"Local\TeacherHelper.Student", out bool first);
        if (!first)
        {
            Shutdown();
            return;
        }

        Log.Init(Path.Combine(AppPaths.LocalDir, "student.log"));
        Log.Info($"Student agent {Version} starting for {Environment.UserName}");
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("Unhandled UI error", args.Exception);
            args.Handled = true;
        };

        // A crash while locked must not leave Task Manager disabled.
        TaskManagerPolicy.Restore();

        _class = ClassFile.Load();
        _config = StudentConfig.Load();
        _state = LocalState.Load();

        _lockScreen = new LockScreen();
        _moonlight = new MoonlightController(_config);
        _moonlight.Failed += message =>
        {
            ApplyState();
            _link.Send(MsgType.Result, new ResultPayload(MsgType.ShareStart, false, message));
        };

        _tray = new TrayIcon();
        _tray.ExitRequested += OnExitRequested;

        _link = new TeacherLink(_class, Dispatcher) { BuildHello = BuildHello };
        _link.Connected += () =>
        {
            _disconnectedSince = null;
            _tray.SetStatus($"متصل بالأستاذ ({_link.TeacherAddress})", true);
        };
        _link.Disconnected += () =>
        {
            _disconnectedSince = DateTime.Now;
            _tray.SetStatus("غير متصل بالأستاذ", false);
        };
        _link.CommandReceived += OnCommand;
        _link.Start();

        _autoUnlockTimer.Tick += (_, _) => CheckAutoUnlock();
        _autoUnlockTimer.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        KeyboardBlocker.Active = false;
        _lockScreen?.Hide();
        _moonlight?.Stop();
        _tray?.Dispose();
        Log.Info("Student agent stopped");
        base.OnExit(e);
    }

    static string Version => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "?";

    StudentState CurrentState() => new(
        Locked: _locked,
        Viewing: _moonlight.IsViewing,
        Paired: _state.IsPaired(_link.TeacherName),
        MoonlightFound: _moonlight.ExePath is not null,
        LockImageHash: File.Exists(LocalState.LockImagePath) ? _state.LockImageHash : null);

    HelloPayload BuildHello(string ip, string mac) =>
        new(Environment.MachineName, Environment.UserName, ip, mac, Version, CurrentState());

    async void OnCommand(Envelope env)
    {
        try
        {
            switch (env.T)
            {
                case MsgType.Lock:
                    _lockInfo = env.Data<LockPayload>();
                    _locked = true;
                    break;

                case MsgType.Unlock:
                    _locked = false;
                    break;

                case MsgType.LockImage:
                    SaveLockImage(env.Data<LockImagePayload>());
                    break;

                case MsgType.ShareStart:
                    if (!_moonlight.Start(env.Data<SharePayload>()))
                        Reply(MsgType.ShareStart, false, "Moonlight غير مثبت على هذا الحاسوب");
                    break;

                case MsgType.ShareStop:
                    _moonlight.Stop();
                    break;

                case MsgType.Clean:
                    int n = await DesktopCleaner.CleanAsync(env.Data<CleanPayload>());
                    Reply(MsgType.Clean, true, $"أُغلق {n}");
                    break;

                case MsgType.Pair:
                    var pair = env.Data<PairPayload>();
                    var (ok, error) = await _moonlight.PairAsync(pair.Host, pair.Pin);
                    if (ok) _state.MarkPaired(_link.TeacherName);
                    Reply(MsgType.Pair, ok, error);
                    break;

                default:
                    Log.Info($"Ignoring unknown command '{env.T}'");
                    return;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Command {env.T} failed", ex);
            Reply(env.T, false, ex.Message);
        }

        ApplyState();
    }

    void Reply(string command, bool ok, string? message) =>
        _link.Send(MsgType.Result, new ResultPayload(command, ok, message));

    /// <summary>Viewing the teacher's screen takes priority over the lock screen; the lock comes back afterwards.</summary>
    void ApplyState()
    {
        if (_locked && !_moonlight.IsViewing)
            _lockScreen.Show(_lockInfo, ImageFor(_lockInfo));
        else
            _lockScreen.Hide();

        KeyboardBlocker.Active = _locked || _moonlight.IsViewing;
        _link.Send(MsgType.Status, CurrentState());
    }

    string? ImageFor(LockPayload info) =>
        info.ImageHash is not null && info.ImageHash == _state.LockImageHash && File.Exists(LocalState.LockImagePath)
            ? LocalState.LockImagePath
            : null;

    void SaveLockImage(LockImagePayload image)
    {
        var bytes = Convert.FromBase64String(image.Data);
        if (Crypto.Sha256Hex(bytes) != image.Hash) throw new InvalidDataException("Lock image hash mismatch");
        Directory.CreateDirectory(AppPaths.LocalDir);
        File.WriteAllBytes(LocalState.LockImagePath, bytes);
        _state.LockImageHash = image.Hash;
        _state.Save();
    }

    /// <summary>If the teacher PC disappears (crash, end of lesson) students must not stay locked forever.</summary>
    void CheckAutoUnlock()
    {
        if (_disconnectedSince is null || _config.AutoUnlockMinutes <= 0) return;
        if (!_locked && !_moonlight.IsViewing) return;
        if (DateTime.Now - _disconnectedSince < TimeSpan.FromMinutes(_config.AutoUnlockMinutes)) return;

        Log.Info("Teacher unreachable for too long: unlocking");
        _locked = false;
        _moonlight.Stop();
        ApplyState();
    }

    void OnExitRequested()
    {
        var password = PasswordPrompt.Ask("خروج", "أدخل كلمة سر القسم لإغلاق برنامج التلميذ:");
        if (password is null) return;
        if (password != _class.ClassPassword)
        {
            MessageBox.Show("كلمة السر غير صحيحة.", "مساعد الأستاذ", MessageBoxButton.OK, MessageBoxImage.Warning,
                MessageBoxResult.OK, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            return;
        }
        Shutdown();
    }
}
