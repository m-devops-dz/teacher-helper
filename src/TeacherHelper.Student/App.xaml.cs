using System.Net;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// Student agent: no main window, only a tray icon. Executes the teacher's commands
/// (lock, show teacher screen, clean desktop) and reports its state back.
/// </summary>
public partial class App : Application
{
    Mutex? _mutex;
    ClassFile _class = null!;
    StudentConfig _config = null!;
    LocalState _state = null!;
    TeacherLink _link = null!;
    LockScreen _lockScreen = null!;
    ViewerController _viewer = null!;
    StreamReceiver _receiver = null!;
    TrayIcon _tray = null!;
    FileReceiver _files = null!;
    ThumbnailSender _thumbs = null!;
    QuizWindow? _quiz;
    volatile bool _viewingNow;
    readonly DispatcherTimer _autoUnlockTimer = new() { Interval = TimeSpan.FromSeconds(10) };

    bool _locked;
    LockPayload _lockInfo = new() { Text = "تابع مع الأستاذ", FontSize = 64 };
    DateTime? _disconnectedSince = DateTime.Now;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Installer helper (no window): "--register-task", run elevated.
        if (e.Args.Length > 0 && e.Args[0] == "--register-task")
        {
            Log.Init(Path.Combine(AppPaths.MachineDir, "install.log"));
            Shutdown(StudentTask.Register(Assembly.GetExecutingAssembly().Location));
            return;
        }

        _mutex = new Mutex(true, @"Local\TeacherHelper.Student", out bool first);
        if (!first)
        {
            Shutdown();
            return;
        }

        Log.Init(Path.Combine(AppPaths.LocalDir, "student.log"));
        Log.Info($"Student agent {Version} starting for {Environment.UserName} on {Environment.OSVersion}");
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
        _viewer = new ViewerController(_config);
        _receiver = new StreamReceiver(_viewer, Dispatcher);
        _receiver.TransportChanged += () => _link.Send(MsgType.Status, CurrentState());
        _viewer.Failed += message =>
        {
            _receiver.Stop();
            ApplyState();
            _link.Send(MsgType.Result, new ResultPayload { Command = MsgType.ShareStart, Ok = false, Message = message });
        };

        _files = new FileReceiver(progress => _link.Send(MsgType.FileProgress, progress));
        _thumbs = new ThumbnailSender(thumb => _link.Send(MsgType.Thumbnail, thumb), () => _viewingNow);

        _tray = new TrayIcon();
        _tray.ExitRequested += OnExitRequested;

        _link = new TeacherLink(_class, Dispatcher) { BuildHello = BuildHello };
        _link.Connected += () =>
        {
            _disconnectedSince = null;
            _tray.SetStatus($"متصل بالأستاذ ({_link.TeacherAddress})", true);
            ResyncQuiz();
        };
        _link.Disconnected += () =>
        {
            _disconnectedSince = DateTime.Now;
            _thumbs.Stop(); // the teacher asks again after reconnecting
            _tray.SetStatus("غير متصل بالأستاذ", false);
        };
        _link.CommandReceived += OnCommand;
        _link.Start();

        _autoUnlockTimer.Tick += (_, _) => CheckAutoUnlock();
        _autoUnlockTimer.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        InputBlocker.Active = false;
        InputBlocker.QuizMode = false;
        _thumbs?.Stop();
        _lockScreen?.Hide();
        _receiver?.Stop();
        _viewer?.Stop();
        _tray?.Dispose();
        if (_tray is not null) Log.Info("Student agent stopped");
        base.OnExit(e);
    }

    static string Version => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "?";

    StudentState CurrentState() => new()
    {
        Locked = _locked,
        Viewing = _viewer.IsViewing,
        Transport = _viewer.IsViewing ? _receiver.Transport : null,
        LockImageHash = File.Exists(LocalState.LockImagePath) ? _state.LockImageHash : null,
        QuizId = _quiz?.QuizId,
    };

    HelloPayload BuildHello(string ip, string mac) => new()
    {
        PcName = Environment.MachineName,
        User = Environment.UserName,
        Ip = ip,
        Mac = mac,
        Version = Version,
        State = CurrentState(),
    };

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
                    StartViewing(env.Data<SharePayload>());
                    break;

                case MsgType.ShareStop:
                    _receiver.Stop();
                    _viewer.Stop();
                    break;

                case MsgType.Clean:
                    int n = await DesktopCleaner.CleanAsync(env.Data<CleanPayload>());
                    Reply(MsgType.Clean, true, $"أُغلق {n}");
                    break;

                case MsgType.Run:
                    StudentActions.Run(env.Data<RunPayload>());
                    Reply(MsgType.Run, true, null);
                    return;

                case MsgType.Power:
                    var power = env.Data<PowerPayload>();
                    Reply(MsgType.Power, true, null);
                    await Task.Run(() => StudentActions.Power(power));
                    return;

                case MsgType.FileOffer:
                    _files.Receive(env.Data<FileOfferPayload>(), _link.TeacherAddress);
                    return;

                case MsgType.ThumbStart:
                    _thumbs.Start(env.Data<ThumbStartPayload>());
                    return;

                case MsgType.ThumbStop:
                    _thumbs.Stop();
                    return;

                case MsgType.QuizStart:
                    StartQuiz(env.Data<QuizStartPayload>());
                    break;

                case MsgType.QuizStop:
                    var stop = env.Data<QuizSubmitPayload>();
                    if (_quiz is not null && (stop.QuizId == "" || stop.QuizId == _quiz.QuizId)) CloseQuiz();
                    break;

                case MsgType.QuizScore:
                    var score = env.Data<QuizScorePayload>();
                    if (_quiz?.QuizId == score.QuizId) _quiz.ShowScore(score.Score, score.Total);
                    return;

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

    void StartViewing(SharePayload share)
    {
        if (!_viewer.Start())
        {
            Reply(MsgType.ShareStart, false, "ffplay.exe غير موجود — أعد تثبيت برنامج التلميذ");
            return;
        }
        var teacher = IPAddress.TryParse(share.Host, out var host) ? host : _link.TeacherAddress;
        if (teacher is null)
        {
            _viewer.Stop();
            Reply(MsgType.ShareStart, false, "عنوان الأستاذ غير معروف");
            return;
        }
        _receiver.Start(share, teacher);
    }

    void Reply(string command, bool ok, string? message) =>
        _link.Send(MsgType.Result, new ResultPayload { Command = command, Ok = ok, Message = message });

    /// <summary>
    /// Priority: the teacher's screen, then a quiz, then the lock screen; whatever was hidden comes back afterwards.
    /// </summary>
    void ApplyState()
    {
        bool viewing = _viewer.IsViewing;
        _viewingNow = viewing;
        if (_locked && !viewing && _quiz is null)
            _lockScreen.Show(_lockInfo, ImageFor(_lockInfo));
        else
            _lockScreen.Hide();

        if (_quiz is not null) _quiz.Visibility = viewing ? Visibility.Hidden : Visibility.Visible;
        InputBlocker.Active = viewing || (_locked && _quiz is null);
        InputBlocker.QuizMode = _quiz is not null && !viewing;
        _link.Send(MsgType.Status, CurrentState());
    }

    // ---------------------------------------------------------------- quiz

    void StartQuiz(QuizStartPayload quiz)
    {
        CloseQuiz();
        var w = new QuizWindow(quiz);
        w.NameEntered += name => _link.Send(MsgType.QuizName, new QuizNamePayload { QuizId = quiz.QuizId, Name = name });
        w.Answered += (question, answer) => _link.Send(MsgType.QuizAnswer,
            new QuizAnswerPayload { QuizId = quiz.QuizId, QuestionId = question, AnswerId = answer });
        w.Submitted += () => _link.Send(MsgType.QuizSubmit, new QuizSubmitPayload { QuizId = quiz.QuizId });
        w.Closed += (_, _) =>
        {
            if (_quiz != w) return;
            _quiz = null;
            ApplyState();
        };
        _quiz = w;
        w.Show();
        Native.ForceForeground(new System.Windows.Interop.WindowInteropHelper(w).Handle);
        Log.Info($"Quiz '{quiz.Title}' started ({quiz.Questions.Count} questions)");
    }

    void CloseQuiz()
    {
        var w = _quiz;
        if (w is null) return;
        _quiz = null;
        w.AllowClose = true;
        w.Close();
    }

    /// <summary>After a Wi-Fi drop: tell the teacher everything entered meanwhile (those messages were lost).</summary>
    void ResyncQuiz()
    {
        var w = _quiz;
        if (w is null) return;
        if (w.StudentName is not null)
            _link.Send(MsgType.QuizName, new QuizNamePayload { QuizId = w.QuizId, Name = w.StudentName });
        foreach (var a in w.Answers)
            _link.Send(MsgType.QuizAnswer, new QuizAnswerPayload { QuizId = w.QuizId, QuestionId = a.Key, AnswerId = a.Value });
        if (w.IsSubmitted)
            _link.Send(MsgType.QuizSubmit, new QuizSubmitPayload { QuizId = w.QuizId });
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
        if (!_locked && !_viewer.IsViewing && _quiz is null) return;
        if (DateTime.Now - _disconnectedSince < TimeSpan.FromMinutes(_config.AutoUnlockMinutes)) return;

        Log.Info("Teacher unreachable for too long: unlocking");
        _locked = false;
        CloseQuiz();
        _receiver.Stop();
        _viewer.Stop();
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
