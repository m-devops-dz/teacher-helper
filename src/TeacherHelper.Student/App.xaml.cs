using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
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
    byte[] _classKey = null!;
    StudentConfig _config = null!;
    LocalState _state = null!;
    TeacherLink _link = null!;
    LockScreen _lockScreen = null!;
    ViewerController _viewer = null!;
    /// <summary>Experimental: the teacher's screen through RDP (exp/rdp-sharing).</summary>
    readonly RdpView _rdp = new();
    bool ViewingAny => _viewer.IsViewing || _rdp.IsViewing;
    StreamReceiver _receiver = null!;

    /// <summary>The share in progress (kept while the student has closed it: taking the permission back reopens it).</summary>
    SharePayload? _share;
    bool _shareActive, _allowClose, _closedByStudent;
    CloseShareButton? _closeButton;

    /// <summary>The last share, kept for "watch again" (not for RDP shares).</summary>
    readonly ShareRecorder _recording = new();
    ReplayPlayer _replayPlayer = null!;
    ReplayButton? _replayButton;
    TrayIcon _tray = null!;
    FileReceiver _files = null!;

    /// <summary>Reports handed out by the teacher: their own receiver, so the results page hears how the download ends.</summary>
    FileReceiver _resultFiles = null!;
    FileSender _fileSender = null!;
    ThumbnailSender _thumbs = null!;
    QuizWindow? _quiz;

    /// <summary>
    /// Quiz messages the teacher has not confirmed yet (key: "name", "submit" or "answer:" + question, per quiz), sent
    /// again every few seconds and after a Wi-Fi drop — also once the quiz window is closed. Only the latest answer
    /// to a question waits here.
    /// </summary>
    readonly Dictionary<string, PendingQuiz> _quizPending = new();
    readonly DispatcherTimer _quizRetry = new() { Interval = TimeSpan.FromSeconds(10) };
    long _quizSeq;

    /// <summary>Quizzes whose teacher confirms the messages (1.3.18+); for the others nothing waits, as before.</summary>
    readonly HashSet<string> _ackedQuizzes = new();

    sealed class PendingQuiz
    {
        public string QuizId = "", Type = "";
        public object Payload = null!;
        public long Seq;
        public DateTime Since, Sent;
    }
    RegisterWindow? _register;
    TodoWindow? _todo;

    /// <summary>
    /// Names sent last and when: sent again every few seconds and after a Wi-Fi drop until the teacher confirms
    /// (the message may have been lost on a link that looked alive).
    /// </summary>
    RegisterNamesPayload? _registered;
    DateTime _registeredAt;
    bool _registerAcked;
    readonly DispatcherTimer _registerRetry = new() { Interval = TimeSpan.FromSeconds(10) };
    WifiGuard _wifi = null!;
    ScreenSender _sender = null!;
    PointerOverlay? _overlay;
    ActivityMonitor _activity = null!;
    ViewStartPayload? _watch;
    bool _controlled, _controlWanted, _helpRaised;
    volatile bool _viewingNow;
    readonly DispatcherTimer _autoUnlockTimer = new() { Interval = TimeSpan.FromSeconds(10) };

    Mutex? _adminMutex;
    readonly DispatcherTimer _flagTimer = new() { Interval = TimeSpan.FromMinutes(5) };

    /// <summary>
    /// Argument of the machine-wide "Run" entry the installer writes: it starts the agent at every sign-in, in every
    /// seat of a multiseat PC (the task's logon trigger is skipped while another seat's agent runs).
    /// </summary>
    const string LogonArgument = "--logon";
    static readonly TimeSpan LogonDelay = TimeSpan.FromSeconds(15);

    const string InstanceMutex = @"Local\TeacherHelper.Student";
    const string AdminInstanceMutex = @"Local\TeacherHelper.Student.Admin";

    bool _locked;
    LockPayload _lockInfo = new() { FontSize = 64 };
    DateTime? _disconnectedSince = DateTime.Now;

    /// <summary>Switches to this language (empty: the setup's pick, else Arabic). True when it changed.</summary>
    bool ApplyLanguage(string? code)
    {
        var before = L.Lang;
        var wanted = L.Normalize(code);
        L.Set(wanted != "" ? wanted : L.MachineDefault());
        if (_lockInfo.Text is "" or null || _lockInfo.Text == _defaultLockText) _lockInfo.Text = _defaultLockText = L.T("تابع مع الأستاذ");
        return L.Lang != before;
    }

    string _defaultLockText = "";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Installer helper (no window): "--register-task", run elevated.
        if (e.Args.Length > 0 && e.Args[0] == "--register-task")
        {
            Log.Init(Path.Combine(AppPaths.MachineDir, "install.log"));
            // The teacher's public key, from the class.json next to the setup (none: the one installed before stays).
            const string keyArg = "--admin-key=";
            var adminKey = e.Args.FirstOrDefault(a => a.StartsWith(keyArg))?.Substring(keyArg.Length);
            try
            {
                if (!string.IsNullOrEmpty(adminKey)) AdminTask.InstallKey(adminKey!);
            }
            catch (Exception ex)
            {
                Log.Error("Installing the teacher key failed", ex);
            }
            Shutdown(StudentTask.Register(Assembly.GetExecutingAssembly().Location));
            return;
        }

        // Uninstaller helper (no window, elevated): undo the restrictions for every account.
        if (e.Args.Length > 0 && e.Args[0] == "--clear-restrictions")
        {
            Log.Init(Path.Combine(AppPaths.MachineDir, "install.log"));
            Shutdown(Restrictions.ClearAllUsers());
            return;
        }

        // Uninstaller helper (no window): remove the Explorer "Send to" shortcut for the current user.
        if (e.Args.Length > 0 && e.Args[0] == "--clear-sendto")
        {
            SendToIntegration.RemoveShortcut();
            Shutdown();
            return;
        }

        // The language the teacher chose last time (else the one picked in the setup), for every window and message.
        try { ApplyLanguage(LocalState.Load().Restrictions.Language); } catch { }

        // Windows Explorer "Send to -> الأستاذ (قاعتي)" invocation: forward paths to the running agent and exit.
        if (e.Args.Length > 0 && e.Args[0] == "--send-to")
        {
            SendToIntegration.ForwardToRunning(e.Args.Skip(1).ToList());
            Shutdown();
            return;
        }

        // "TeacherHelper Policies" task (no window, SYSTEM): apply the restrictions the agents asked for.
        if (e.Args.Length > 0 && e.Args[0] == "--apply-policies")
        {
            Log.Init(Path.Combine(AppPaths.MachineDir, "policies.log"));
            Shutdown(Restrictions.ApplyRequests());
            return;
        }

        // "TeacherHelper DeepFreeze" task (no window, SYSTEM): thaw / freeze Deep Freeze the agent asked for.
        if (e.Args.Length > 0 && e.Args[0] == "--deep-freeze")
        {
            Log.Init(Path.Combine(AppPaths.MachineDir, "deepfreeze.log"));
            // Deep Freeze (dfctl) and "تجميد قاعتي" (freez.exe) share the task; each looks for its own request.
            int deepFreeze = DeepFreeze.Apply();
            Shutdown(Math.Max(deepFreeze, Freez.Apply()));
            return;
        }

        // "TeacherHelper Admin" task (no window, SYSTEM): run what the teacher signed with its key.
        if (e.Args.Length > 0 && e.Args[0] == "--admin-task")
        {
            Log.Init(Path.Combine(AppPaths.MachineDir, "admin.log"));
            Shutdown(AdminTask.Apply());
            return;
        }

        // A setup started by that task ends by starting the agent, as SYSTEM and on no desktop: the students' own
        // agents come back through the "TeacherHelper Student" task within a minute.
        if (System.Security.Principal.WindowsIdentity.GetCurrent().IsSystem)
        {
            Shutdown();
            return;
        }

        // Started by the "every user" sign-in entry: let the task start the administrator agent first (see TakeInstance).
        // Logged (startup.log, this user) so a seat whose agent did not appear can be checked.
        bool logon = e.Args.Contains(LogonArgument);
        if (logon)
        {
            StartupLog($"sign-in start, session {Process.GetCurrentProcess().SessionId}, {Environment.UserName}, " +
                       (ShellLauncher.IsElevated ? "administrator" : "normal rights"));
            Thread.Sleep(LogonDelay);
        }

        bool exited = ExitedThisSession;
        if (exited || !TakeInstance(out int replaced))
        {
            if (logon) StartupLog(exited ? "closed with the class password in this session: not started" : "an agent already runs in this session");
            Shutdown();
            return;
        }

        Log.Init(Path.Combine(AppPaths.LocalDir, "student.log"));
        if (replaced > 0) Log.Info($"Replaced {replaced} agent(s) without administrator rights in this session");
        Log.Info($"Student agent {Version} starting for {Environment.UserName} (session of {ShellLauncher.SessionUser}) on {Environment.OSVersion}" +
                 (ShellLauncher.IsElevated ? " (administrator)" : " (not administrator: the account is a standard user)"));
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("Unhandled UI error", args.Exception);
            args.Handled = true;
        };

        _class = ClassFile.Load();
        _config = StudentConfig.Load();
        _state = LocalState.Load();

        // The teacher's restrictions stay on between lessons; a crash while locked must not leave Task Manager disabled.
        _classKey = Crypto.DeriveClassKey(_class.ClassPassword);
        Restrictions.Apply(_state.Restrictions, locked: false, _classKey);
        PowerKeeper.Apply(_state.Restrictions.KeepAwake);
        Keyboards.Apply(_state.Restrictions);
        StartResolutionGuard();

        _lockScreen = new LockScreen();
        // Lock windows and picture ready before the teacher's first "lock" (once the PC has settled after sign-in).
        var prepare = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(20) };
        prepare.Tick += (_, _) =>
        {
            prepare.Stop();
            _lockScreen.Prepare(CachedLockImage());
        };
        prepare.Start();
        _viewer = new ViewerController(_config);
        _receiver = new StreamReceiver(_viewer, Dispatcher);
        _recording.Clear(); // a recording left by the last session (its button is gone)
        _viewer.Recorder = _recording;
        _viewer.Raised += () => _closeButton?.Raise();
        _replayPlayer = new ReplayPlayer(_recording, Dispatcher);
        _replayPlayer.Closed += ApplyState;
        _receiver.TransportChanged += () => _link.Send(MsgType.Status, CurrentState());
        _viewer.Failed += message =>
        {
            _receiver.Stop();
            ApplyState();
            _link.Send(MsgType.Result, new ResultPayload { Command = MsgType.ShareStart, Ok = false, Message = message });
        };

        _files = new FileReceiver(progress => _link.Send(MsgType.FileProgress, progress));
        _resultFiles = new FileReceiver(progress =>
        {
            _link.Send(MsgType.FileProgress, progress);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_results is not { } w) return;
                if (progress.Error is not null) w.OnFailed(progress.Id, progress.Error);
                else if (!progress.Done) w.OnProgress(progress.Id, progress.Percent);
            }));
        });
        _sender = new ScreenSender();
        _sender.Ended += () => Dispatcher.InvokeAsync(EndWatch);
        _thumbs = new ThumbnailSender(thumb => _link.Send(MsgType.Thumbnail, thumb), () => _viewingNow || _sender.IsSending);
        _activity = new ActivityMonitor(a => _link.Send(MsgType.Activity, a));
        InputInjector.Refused += message => Reply(MsgType.Input, false, message);

        _tray = new TrayIcon();
        _tray.ExitRequested += OnExitRequested;
        _tray.SendFileRequested += OnSendFileRequested;
        _tray.HelpToggled += () => SetHelp(!_helpRaised, fromTeacher: false);
        _tray.PasswordFixRequested += OnPasswordFix;
        _lockScreen.Reasserted += () => _overlay?.Raise();

        _link = new TeacherLink(_class, Dispatcher) { BuildHello = BuildHello };
        _fileSender = new FileSender(_link, _tray, Dispatcher);
        SendToIntegration.EnsureShortcut(Assembly.GetExecutingAssembly().Location);
        SendToIntegration.StartIpcServer(paths => _fileSender.StartSend(paths));
        _wifi = new WifiGuard(Dispatcher, () => _link.IsConnected);
        _wifi.Update(_state.Restrictions);
        _wifi.SsidChanged += () => _link.Send(MsgType.Status, CurrentState());
        _wifi.EventQueued += FlushWifiEvents;
        _wifi.Start();

        _link.Connected += () =>
        {
            _disconnectedSince = null;
            _tray.SetPasswordFix(false);
            _tray.SetStatus(L.T("متصل بالأستاذ ({0})", _link.TeacherAddress), true);
            ResyncQuiz();
            RetryQuiz(skipQuiz: _quiz?.QuizId);
            ResendNames();
            SendTodoProgress();
            FlushWifiEvents();
            _activity.SendNow();
        };
        _link.Disconnected += () =>
        {
            _disconnectedSince = DateTime.Now;
            _thumbs.Stop(); // the teacher asks again after reconnecting
            EndWatch();
            _tray.SetStatus(L.T("غير متصل بالأستاذ"), false);
        };
        _link.CommandReceived += OnCommand;
        _link.Rejected += teacher =>
        {
            _tray.SetPasswordFix(true);
            _tray.SetStatus(L.T("كلمة سر القسم تختلف عن الأستاذ «{0}»", teacher), false);
            if (_rejectionShown) return;
            _rejectionShown = true;
            _tray.ShowWarning(L.T("كلمة سر القسم على هذا الحاسوب تختلف عن كلمة سر الأستاذ «{0}».\nانقر بالزر الأيمن على هذه الأيقونة ← «إدخال كلمة سر القسم الصحيحة».", teacher));
        };
        _link.Start();

        _registerRetry.Tick += (_, _) => ResendNames();
        _quizRetry.Tick += (_, _) => RetryQuiz();
        _autoUnlockTimer.Tick += (_, _) => CheckAutoUnlock();
        _autoUnlockTimer.Start();
        if (ShellLauncher.IsElevated)
        {
            // Seats that sign in later: their "run as administrator" flag would keep their agent from starting next time.
            var exe = Assembly.GetExecutingAssembly().Location;
            _flagTimer.Tick += (_, _) => Task.Run(() => RunAsAdminFlag.Clear(exe));
            _flagTimer.Start();
            Task.Run(() => RunAsAdminFlag.Clear(exe));
        }
        _activity.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        InputBlocker.Active = false;
        InputBlocker.QuizMode = false;
        _thumbs?.Stop();
        _sender?.Stop();
        InputBlocker.AllowInjected = false;
        _lockScreen?.Hide();
        if (_state is not null) Restrictions.Apply(_state.Restrictions, locked: false, _classKey, exiting: true);
        PowerKeeper.Release();
        _receiver?.Stop();
        _viewer?.Stop();
        _rdp.Stop();
        _replayPlayer?.Close();
        _recording.End();
        SendToIntegration.StopIpcServer();
        _tray?.Dispose();
        if (_tray is not null) Log.Info("Student agent stopped");
        base.OnExit(e);
    }

    static string Version => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "?";

    StudentState CurrentState()
    {
        var freez = Freez.Read();
        var state = BaseState();
        state.DeepFreeze = Freez.Badge(freez) ?? state.DeepFreeze;
        state.Freez = freez is null ? null : freez.State ?? "none";
        state.FreezNext = freez?.Next;
        state.FreezSetup = freez?.Setup;
        state.FreezSetupMessage = freez?.SetupMessage;
        state.FreezNote = freez?.Note;
        return state;
    }

    StudentState BaseState() => new()
    {
        Locked = _locked,
        Viewing = ViewingAny,
        Transport = _rdp.IsViewing ? Transport.Rdp : _viewer.IsViewing ? _receiver.Transport : null,
        LockImageHash = File.Exists(LocalState.LockImagePath) ? _state.LockImageHash : null,
        QuizId = _quiz?.QuizId,
        QuizSecondsLeft = _quiz is null ? null : _quiz.SecondsLeft ?? -1,
        QuizTimedOut = _quiz?.TimedOut ?? false,
        QuizWaiting = _quiz?.Waiting ?? false,
        QuizName = _quiz?.StudentName,
        Ssid = _wifi?.Ssid,
        Keyboards = KeyboardLayouts.Installed(),
        HelpRaised = _helpRaised,
        DeepFreeze = DeepFreeze.ReadStatus(),
        ScreenWidth = System.Windows.Forms.Screen.PrimaryScreen.Bounds.Width,
        ScreenHeight = System.Windows.Forms.Screen.PrimaryScreen.Bounds.Height,
        TodoId = _todo?.Id,
        ShareClosed = _shareActive && _closedByStudent,
        Replay = _replayButton is not null,
    };

    HelloPayload BuildHello(string ip, string mac) => new()
    {
        PcName = Environment.MachineName,
        User = ShellLauncher.SessionUser,
        Session = Process.GetCurrentProcess().SessionId,
        Pid = Process.GetCurrentProcess().Id,
        Ip = ip,
        Mac = mac,
        Version = Version,
        State = CurrentState(),
        Admin = ShellLauncher.IsElevated ? AdminMode.Elevated : AdminTask.InstalledKey() is null ? AdminMode.None : AdminMode.Key,
        AdminKeyId = AdminTask.InstalledKey() is { } adminKey ? Crypto.KeyId(adminKey) : null,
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
                    OnShareStart(env.Data<SharePayload>());
                    break;

                case MsgType.ShareStop:
                    EndShare();
                    break;

                case MsgType.ShareAllowClose:
                    OnShareAllowClose(env.Data<ShareAllowClosePayload>().Allow);
                    break;

                case MsgType.ReplayClear:
                    ClearReplay();
                    break;

                case MsgType.ShareCursorShape:
                {
                    var shape = env.Data<CursorShapePayload>();
                    _viewer.AddCursorShape(shape);
                    _recording.AddShape(shape);
                    return; // no state change: no status reply 30 times a second
                }

                case MsgType.ShareCursor:
                {
                    var position = env.Data<ShareCursorPayload>();
                    _viewer.MoveCursor(position);
                    if (_viewer.IsViewing) _recording.AddCursor(position);
                    return; // no state change: no status reply 30 times a second
                }

                case MsgType.Clean:
                    int n = await DesktopCleaner.CleanAsync(env.Data<CleanPayload>());
                    Reply(MsgType.Clean, true, L.T("أُغلق {0}", n));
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

                case MsgType.Resolution:
                    var res = env.Data<ResolutionPayload>();
                    _state.KeptResolution = res.Keep ? res : null;
                    _state.Save();
                    var resError = ScreenResolution.Apply(res.Width, res.Height);
                    var now = ScreenResolution.Current;
                    Reply(MsgType.Resolution, resError is null, resError ?? L.T("الدقة: {0}×{1}", now.Width, now.Height));
                    _link.Send(MsgType.Status, CurrentState());
                    return;

                case MsgType.DeepFreeze:
                    var df = env.Data<DeepFreezePayload>();
                    try
                    {
                        DeepFreeze.Send(df, _classKey);
                        Reply(MsgType.DeepFreeze, true, null);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Deep Freeze request failed", ex);
                        Reply(MsgType.DeepFreeze, false, L.T("تعذّر تنفيذ أمر Deep Freeze"));
                    }
                    return;

                case MsgType.Freez:
                    try
                    {
                        if (Freez.Read() is null) throw new InvalidOperationException(L.T("تجميد قاعتي غير مثبّت على هذا الحاسوب"));
                        Freez.Send(env.Data<FreezPayload>(), _classKey);
                        Reply(MsgType.Freez, true, null);
                        WatchFreez(TimeSpan.FromMinutes(2));
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Freez request failed", ex);
                        Reply(MsgType.Freez, false, ex is InvalidOperationException ? ex.Message : L.T("تعذّر تنفيذ أمر تجميد قاعتي"));
                    }
                    return;

                case MsgType.FreezInstall:
                    StartUpgrade(env.Data<UpgradePayload>(), MsgType.FreezInstall);
                    WatchFreez(TimeSpan.FromMinutes(10));
                    return;

                case MsgType.FileOffer:
                    _files.Receive(env.Data<FileOfferPayload>(), _link.TeacherAddress);
                    return;

                case MsgType.StudentFileAck:
                    _fileSender.OnAck(env.Data<StudentFileAckPayload>());
                    return;

                case MsgType.StudentFileDone:
                    _fileSender.OnDone(env.Data<StudentFileDonePayload>());
                    return;

                case MsgType.Upgrade:
                    StartUpgrade(env.Data<UpgradePayload>(), MsgType.Upgrade);
                    return;

                case MsgType.AdminRun:
                    Reply(MsgType.AdminRun, true, RunAsAdmin(env.Data<AdminRunPayload>()));
                    return;

                case MsgType.ThumbStart:
                    _thumbs.Start(env.Data<ThumbStartPayload>());
                    return;

                case MsgType.ThumbStop:
                    _thumbs.Stop();
                    return;

                case MsgType.QuizStart:
                    var start = env.Data<QuizStartPayload>();
                    if (start.Acks) _ackedQuizzes.Add(start.QuizId);
                    // Sent again by the teacher (more time, a copy after a slow Wi-Fi...): what the student entered and
                    // the teacher did not have yet when sending it is kept, and sent to the teacher again.
                    // "Start over" (Reset) drops it.
                    bool again = _quiz is { } shown && shown.QuizId == start.QuizId && !start.Reset;
                    bool nameDone = false;
                    if (again)
                    {
                        var old = _quiz!;
                        if (old.StudentName is { } typed)
                        {
                            nameDone = true;
                            if (string.IsNullOrWhiteSpace(start.Name)) start.Name = typed;
                        }
                        start.Selections ??= new Dictionary<string, List<string>>();
                        foreach (var a in old.Answers.Where(a => !start.Selections.ContainsKey(a.Key)))
                            start.Selections[a.Key] = new List<string>(a.Value);
                        // A copy of a quiz started meanwhile, made while it was waiting: the start is not undone.
                        if (!old.Waiting) start.Waiting = false;
                    }
                    foreach (var key in _quizPending.Where(p => p.Value.QuizId == start.QuizId).Select(p => p.Key).ToList())
                        _quizPending.Remove(key);
                    StartQuiz(start, nameDone);
                    if (again)
                    {
                        Log.Info("Quiz sent again by the teacher: the name and answers already entered are kept");
                        ResyncQuiz();
                    }
                    break;

                case MsgType.QuizBegin:
                    var begin = env.Data<QuizTimePayload>();
                    if (_quiz?.QuizId == begin.QuizId && _quiz.Waiting)
                    {
                        _quiz.Begin(begin.SecondsLeft);
                        Log.Info("Quiz started by the teacher");
                    }
                    break;

                case MsgType.QuizStop:
                    var stop = env.Data<QuizSubmitPayload>();
                    if (_quiz is not null && (stop.QuizId == "" || stop.QuizId == _quiz.QuizId)) CloseQuiz();
                    break;

                case MsgType.Restrictions:
                    var restrictions = env.Data<RestrictionsPayload>();
                    // An older teacher sends no language: keep the one this PC had.
                    if (L.Normalize(restrictions.Language) == "") restrictions.Language = _state.Restrictions.Language;
                    _state.Restrictions = restrictions;
                    _state.Save();
                    if (ApplyLanguage(restrictions.Language))
                    {
                        Log.Info("Language: " + L.Lang);
                        _tray.Relabel();
                        if (_link.IsConnected) _tray.SetStatus(L.T("متصل بالأستاذ ({0})", _link.TeacherAddress), true);
                    }
                    _wifi.Update(_state.Restrictions);
                    PowerKeeper.Apply(_state.Restrictions.KeepAwake);
                    Keyboards.Apply(_state.Restrictions);
                    _resolutionCheck.Start();
                    Log.Info($"Restrictions: Ctrl+Alt+Del {_state.Restrictions.BlockCtrlAltDel}, Task Manager {_state.Restrictions.DisableTaskManager}, " +
                             $"network icon hidden {_state.Restrictions.HideNetworkIcon}, allowed Wi-Fi: {string.Join(", ", _state.Restrictions.AllowedSsids ?? new List<string>())}");
                    break;

                case MsgType.WifiScan:
                    var networks = await _wifi.ScanAsync();
                    _link.Send(MsgType.WifiNetworks, new WifiNetworksPayload { Networks = networks });
                    return;

                case MsgType.ViewStart:
                    await StartWatchAsync(env.Data<ViewStartPayload>());
                    return;

                case MsgType.ViewStop:
                    EndWatch();
                    return;

                case MsgType.Pointer:
                    if (_watch is not null) _overlay?.Update(env.Data<PointerPayload>());
                    return;

                case MsgType.Input:
                    OnInput(env.Data<InputPayload>());
                    return;

                case MsgType.HelpRequest:
                    SetHelp(env.Data<HelpPayload>().Raised, fromTeacher: true);
                    return;

                case MsgType.NetTest:
                    var netTest = await NetTester.RunAsync(env.Data<NetTestPayload>(), _link.TeacherAddress);
                    _link.Send(MsgType.NetTestResult, netTest);
                    return;

                case MsgType.QuizScore:
                    var score = env.Data<QuizScorePayload>();
                    if (_quiz?.QuizId == score.QuizId)
                        _quiz.ShowScore(score.OutOf > 0 ? score.Points : score.Score, score.OutOf > 0 ? score.OutOf : score.Total);
                    return;

                case MsgType.QuizAck:
                    OnQuizAck(env.Data<QuizAckPayload>());
                    return;

                case MsgType.QuizReview:
                    ShowReview(env.Data<QuizReviewPayload>());
                    return;

                case MsgType.QuizReviewClose:
                    var closeReview = env.Data<QuizSubmitPayload>();
                    if (_review is { } open && (closeReview.QuizId == "" || closeReview.QuizId == open.QuizId))
                    {
                        open.Close();
                        Log.Info("Quiz correction closed by the teacher");
                    }
                    return;

                case MsgType.QuizFont:
                    var font = env.Data<QuizFontPayload>();
                    if (_quiz?.QuizId == font.QuizId) _quiz.SetFontPercent(font.FontPercent);
                    return;

                case MsgType.QuizTime:
                    var time = env.Data<QuizTimePayload>();
                    if (_quiz?.QuizId == time.QuizId) _quiz.SetTimeLeft(time.SecondsLeft);
                    return;

                case MsgType.RegisterStart:
                    var registerStart = env.Data<RegisterStartPayload>();
                    // Asked again after a Wi-Fi drop although the names were typed: send them, no new page.
                    if (_registered is not null && _registered.Id == registerStart.Id && _register is null)
                    {
                        _registerAcked = false;
                        ResendNames();
                    }
                    else StartRegister(registerStart);
                    return;

                case MsgType.RegisterAck:
                    if (_registered is not null && _registered.Id == env.Data<RegisterStopPayload>().Id)
                    {
                        _registerAcked = true;
                        _registerRetry.Stop();
                        Log.Info("Names received by the teacher");
                    }
                    return;

                case MsgType.RegisterStop:
                    var registerStop = env.Data<RegisterStopPayload>();
                    if (_register is not null && (registerStop.Id == "" || registerStop.Id == _register.RequestId)) CloseRegister();
                    return;

                case MsgType.ResultsStart:
                    ShowResults(env.Data<ResultsStartPayload>());
                    return;

                case MsgType.ResultsStop:
                    var resultsStop = env.Data<ResultsStopPayload>();
                    if (_results is { } shownResults && (resultsStop.Id == "" || resultsStop.Id == shownResults.RequestId)) CloseResults();
                    return;

                case MsgType.ResultsFile:
                    var resultsFile = env.Data<ResultsFilePayload>();
                    if (_results is { } waiting && waiting.RequestId == resultsFile.Id)
                    {
                        waiting.OnFile(resultsFile);
                        if (resultsFile.Offer is { } reportOffer)
                        {
                            _resultFiles.Receive(reportOffer, _link.TeacherAddress, saved =>
                                Dispatcher.BeginInvoke(new Action(() =>
                                {
                                    if (saved.Count > 0) _results?.OnSaved(reportOffer.Id, saved[0]);
                                })));
                        }
                    }
                    return;

                case MsgType.TodoStart:
                    ShowTodo(env.Data<TodoStartPayload>());
                    break;

                case MsgType.TodoStop:
                    var todoStop = env.Data<TodoStopPayload>();
                    if (_todo is not null && (todoStop.Id == "" || todoStop.Id == _todo.Id)) CloseTodo();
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

    /// <summary>
    /// A share starts, or the one in progress is sent again (reconnection, pointer mode changed, teacher restarted):
    /// then the recording goes on, and a student who closed it (allowed) keeps it closed.
    /// </summary>
    void OnShareStart(SharePayload share)
    {
        bool continuing = _shareActive;
        _share = share;
        _shareActive = true;
        _allowClose = share.AllowClose;
        if (!continuing || !_allowClose) _closedByStudent = false;
        if (!continuing)
        {
            ClearReplayButton();
            if (string.IsNullOrEmpty(share.RdpInvitation)) _recording.Begin(share);
            else _recording.Clear(); // RDP: no stream on this PC to keep
        }
        else _recording.Continue(share);
        if (!_closedByStudent) StartViewing(share);
    }

    void EndShare()
    {
        _shareActive = false;
        _allowClose = false;
        _closedByStudent = false;
        _share = null;
        _receiver.Stop();
        _viewer.Stop();
        _rdp.Stop();
        _recording.End();
    }

    void OnShareAllowClose(bool allow)
    {
        _allowClose = allow && _shareActive;
        Log.Info(allow ? "The teacher allows closing the share" : "The teacher no longer allows closing the share");
        // Taken back: the screen comes back on this PC if the student had closed it.
        if (!allow && _closedByStudent && _share is { } share)
        {
            _closedByStudent = false;
            StartViewing(share);
        }
    }

    void CloseShareByStudent()
    {
        if (!_allowClose || !_shareActive || _closedByStudent) return;
        _closedByStudent = true;
        _receiver.Stop();
        _viewer.Stop();
        _rdp.Stop();
        Log.Info("The student closed the share (allowed by the teacher)");
        ApplyState();
    }

    void OpenReplay()
    {
        if (_viewer.ExePath is not { } ffplay || _shareActive) return;
        if (!_replayPlayer.Open(ffplay)) Log.Info("Replay not opened");
        ApplyState();
    }

    /// <summary>The teacher removed the "watch again" button.</summary>
    void ClearReplay()
    {
        ClearReplayButton();
        _recording.Clear();
        Log.Info("Share replay removed by the teacher");
    }

    void ClearReplayButton()
    {
        _replayPlayer.Close();
        var w = _replayButton;
        _replayButton = null;
        w?.Close();
    }

    void StartViewing(SharePayload share)
    {
        if (!string.IsNullOrEmpty(share.RdpInvitation))
        {
            // Experimental: the picture through RDP; the H.264 player must not run at the same time.
            _receiver.Stop();
            _viewer.Stop();
            try
            {
                _rdp.Start(share);
            }
            catch (Exception ex)
            {
                Log.Error("RDP view could not start", ex);
                _rdp.Stop();
                Reply(MsgType.ShareStart, false, L.T("تعذر عرض شاشة الأستاذ عبر RDP: ") + ex.Message);
            }
            return;
        }
        _rdp.Stop();
        if (!_viewer.Start(share))
        {
            Reply(MsgType.ShareStart, false, L.T("ffplay.exe غير موجود — أعد تثبيت برنامج التلميذ"));
            return;
        }
        var teacher = IPAddress.TryParse(share.Host, out var host) ? host : _link.TeacherAddress;
        if (teacher is null)
        {
            _viewer.Stop();
            Reply(MsgType.ShareStart, false, L.T("عنوان الأستاذ غير معروف"));
            return;
        }
        _receiver.Start(share, teacher);
    }

    // ---------------------------------------------------------------- the teacher watches this PC

    async Task StartWatchAsync(ViewStartPayload view)
    {
        var teacher = IPAddress.TryParse(view.Host, out var host) ? host : _link.TeacherAddress;
        if (teacher is null)
        {
            Reply(MsgType.ViewStart, false, L.T("عنوان الأستاذ غير معروف"));
            return;
        }
        try
        {
            await _sender.StartAsync(view, teacher);
        }
        catch (Exception ex)
        {
            Log.Error("Sending the screen failed", ex);
            _controlWanted = false;
            Reply(MsgType.ViewStart, false, ex is FileNotFoundException ? ex.Message : L.T("تعذر إرسال الشاشة: ") + ex.Message);
            return;
        }
        _watch = view;
        _controlled = false;
        InputBlocker.AllowInjected = false;
        _overlay ??= new PointerOverlay();
        _overlay.Begin(Notice());
        // "Control" pressed while the stream was still starting: it was kept until now.
        SetControlled(_controlWanted && view.AllowControl);
        _tray.SetStatus(L.T("الأستاذ يشاهد شاشتك"), true);
        Reply(MsgType.ViewStart, true, null);
        if (_controlWanted) ReplyControl();
    }

    string? Notice() => _watch is null ? null
        : _controlled ? L.T("الأستاذ يتحكم في حاسوبك")
        : _watch.ShowNotice ? L.T("الأستاذ يشاهد شاشتك") : null;

    void EndWatch()
    {
        _sender.Stop();
        if (_watch is null) return;
        _watch = null;
        _controlled = _controlWanted = false;
        InputBlocker.AllowInjected = false;
        _overlay?.End();
        if (_link.IsConnected) _tray.SetStatus(L.T("متصل بالأستاذ ({0})", _link.TeacherAddress), true);
    }

    void OnInput(InputPayload input)
    {
        if (input.Kind == InputKind.Control)
        {
            // May arrive before the screen stream is up (teacher clicked "Control" at once): remember it.
            _controlWanted = input.On;
            if (_watch is null) return; // answered once the stream starts (StartWatchAsync)
            if (_watch.AllowControl) SetControlled(input.On);
            ReplyControl();
            return;
        }
        if (_controlled) InputInjector.Apply(input);
        else if (input.Kind is InputKind.Down or InputKind.Key) Log.Info($"Control input ignored ({input.Kind}): control is off");
    }

    /// <summary>
    /// The teacher's viewer shows whether control really started (an old agent never answers), and whether programs
    /// run as administrator obey too: only when this agent runs as administrator (the student's account is one).
    /// </summary>
    void ReplyControl() => Reply(MsgType.Input, _controlled == _controlWanted,
        _controlled ? (ShellLauncher.IsElevated ? "admin" : "limited") : _controlWanted ? L.T("التحكم غير مسموح في هذه المشاهدة") : null);

    void SetControlled(bool on)
    {
        if (on == _controlled) return;
        _controlled = on;
        InputBlocker.AllowInjected = on;
        _sender.SetControlled(on);
        _overlay?.Update(new PointerPayload { Visible = false });
        _overlay?.SetNotice(Notice());
        Log.Info(on ? "The teacher took control of this PC" : "The teacher released control");
    }

    // ---------------------------------------------------------------- help, Wi-Fi

    void SetHelp(bool raised, bool fromTeacher)
    {
        if (raised == _helpRaised) return;
        _helpRaised = raised;
        _tray.SetHelp(raised);
        if (!fromTeacher)
        {
            _link.Send(MsgType.HelpRequest, new HelpPayload { Raised = raised });
            _tray.ShowBalloon(raised
                ? _link.IsConnected ? L.T("تم إرسال طلبك، سيأتي الأستاذ قريباً.") : L.T("سيصل طلبك عند الاتصال بالأستاذ.")
                : L.T("تم إلغاء طلب المساعدة."));
        }
        _link.Send(MsgType.Status, CurrentState());
    }

    void FlushWifiEvents()
    {
        if (!_link.IsConnected) return;
        while (_wifi.TryDequeueEvent(out var e)) _link.Send(MsgType.WifiEvent, e);
    }

    /// <summary>
    /// Downloads a setup and runs it silently: a new version of this program (<see cref="MsgType.Upgrade"/>: it closes
    /// this program, replaces it and starts it again; the teacher sees the new version when it reconnects), or
    /// FreezSetup.exe (<see cref="MsgType.FreezInstall"/>: installs "تجميد قاعتي", which then restarts the PC by itself
    /// and reports its steps in the state). Needs the agent to run as administrator, or the teacher's key.
    /// </summary>
    void StartUpgrade(UpgradePayload p, string command)
    {
        bool freez = command == MsgType.FreezInstall;
        string what = freez ? L.T("تثبيت تجميد قاعتي") : L.T("التحديث");
        // A standard account: through the SYSTEM task, which only takes what the teacher's key signed.
        bool byTask = !ShellLauncher.IsElevated;
        if (byTask)
        {
            var key = AdminTask.InstalledKey();
            if (key is null)
            {
                Reply(command, false, L.T("لا يمكن {0} عن بعد: حساب التلميذ ليس حساب مسؤول، وهذا الحاسوب لا يملك مفتاح الأستاذ ", what) +
                                      L.T("(ثبّت برنامج التلميذ عليه مرة واحدة مع ملف class.json الجديد)"));
                return;
            }
            if (p.Request is null || !Crypto.Verify(key, p.Request.SignedText(), p.Request.Signature))
            {
                Reply(command, false, L.T("لا يمكن {0} عن بعد: مفتاح الأستاذ على هذا الحاسوب ليس مفتاح هذا الأستاذ", what));
                return;
            }
        }
        // Never where the teacher says: the setup goes to this user's own folder.
        p.Offer.Destination = Path.Combine(AppPaths.LocalDir, freez ? "freez" : "upgrade");
        p.Offer.Overwrite = true;
        _files.Receive(p.Offer, _link.TeacherAddress, saved =>
        {
            try
            {
                var setup = saved[0];
                if (!Crypto.SameText(Crypto.FileSha256(setup), p.Sha256.ToUpperInvariant()))
                    throw new InvalidDataException(L.T("الملف تلف أثناء النقل"));
                if (byTask)
                {
                    AdminTask.Send(p.Request!, setup);
                    Log.Info($"{(freez ? "Freez setup" : "Upgrade to " + (p.Version ?? "?"))}: handed to the SYSTEM task");
                    Reply(command, true, null);
                    return;
                }
                var log = Path.Combine(AppPaths.LocalDir, freez ? "freez-setup.log" : "upgrade-setup.log");
                Process.Start(new ProcessStartInfo(setup, $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=\"{log}\"") { UseShellExecute = false })?.Dispose();
                Log.Info($"{(freez ? "Freez setup" : "Upgrade to " + (p.Version ?? "?"))}: started {setup}");
                Reply(command, true, null);
            }
            catch (Exception ex)
            {
                Log.Error($"Starting {(freez ? "the Freez setup" : "the upgrade")} failed", ex);
                Reply(command, false, L.T("تعذر بدء {0}: ", what) + ex.Message);
            }
        });
    }

    /// <summary>
    /// A command with administrator rights: by the agent itself on an administrator account, else through the SYSTEM
    /// task (teacher key), else with the administrator name and password the teacher typed. Returns a note for the
    /// teacher; throws when none of the three is possible.
    /// </summary>
    string? RunAsAdmin(AdminRunPayload p)
    {
        if (ShellLauncher.IsElevated)
        {
            StudentActions.Run(new RunPayload { Kind = RunKind.Command, Target = p.Command });
            return null;
        }
        var key = AdminTask.InstalledKey();
        if (key is not null && p.Request is not null && Crypto.Verify(key, p.Request.SignedText(), p.Request.Signature))
        {
            AdminTask.Send(p.Request, null);
            return null;
        }
        if (!string.IsNullOrEmpty(p.User))
        {
            StudentActions.RunAs(p.Command, p.User!, p.Password ?? "");
            return L.T("شُغِّل بحساب ") + p.User;
        }
        throw new InvalidOperationException(key is null
            ? L.T("حساب التلميذ ليس حساب مسؤول، وهذا الحاسوب لا يملك مفتاح الأستاذ: ثبّت برنامج التلميذ عليه مع ملف class.json الجديد، أو اكتب اسم وكلمة سر حساب مسؤول")
            : L.T("مفتاح الأستاذ على هذا الحاسوب ليس مفتاح هذا الأستاذ: أعد تثبيت برنامج التلميذ عليه مع ملف class.json الجديد، أو اكتب اسم وكلمة سر حساب مسؤول"));
    }

    // ---------------------------------------------------------------- screen resolution

    DispatcherTimer _resolutionCheck = null!;
    DateTime _resolutionFixed = DateTime.MinValue;

    /// <summary>
    /// A resolution the teacher asked to keep is put back a few seconds after the student changes it (or at logon),
    /// while the teacher's "screen resolution" add-on is on. At most every 10 s: a mode Windows refuses is not hammered.
    /// </summary>
    void StartResolutionGuard()
    {
        _resolutionCheck = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _resolutionCheck.Tick += (_, _) =>
        {
            _resolutionCheck.Stop();
            KeepResolution();
        };
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        {
            _resolutionCheck.Stop();
            _resolutionCheck.Start();
        }));
        _resolutionCheck.Start();
    }

    void KeepResolution()
    {
        try
        {
            if (_state.KeptResolution is not { } kept || !_state.Restrictions.ResolutionAddon) return;
            if (ScreenResolution.Resolve(kept.Width, kept.Height) is not { } wanted || ScreenResolution.Current == wanted) return;
            if (DateTime.Now - _resolutionFixed < TimeSpan.FromSeconds(10))
            {
                _resolutionCheck.Start(); // look again later
                return;
            }
            _resolutionFixed = DateTime.Now;
            Log.Info("Screen resolution changed on the PC: putting back the teacher's");
            ScreenResolution.Apply(kept.Width, kept.Height);
            if (_link.IsConnected) _link.Send(MsgType.Status, CurrentState());
        }
        catch (Exception ex)
        {
            Log.Error("Keeping the screen resolution failed", ex);
        }
    }

    // ---------------------------------------------------------------- "تجميد قاعتي": changes made by the SYSTEM task

    DispatcherTimer? _freezWatch;
    DateTime _freezWatchUntil;
    string? _freezSeen;

    /// <summary>
    /// The state is sent on events only, and freez.exe / its setup change HKLM\SOFTWARE\Freez from another process: for a
    /// while after a request, look every 2 s and send the state when it changed (the answer, the setup steps, the next mode).
    /// </summary>
    void WatchFreez(TimeSpan duration)
    {
        _freezWatchUntil = DateTime.UtcNow + duration;
        _freezSeen = FreezSignature();
        if (_freezWatch is null)
        {
            _freezWatch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _freezWatch.Tick += (_, _) =>
            {
                if (DateTime.UtcNow > _freezWatchUntil) _freezWatch!.Stop();
                var now = FreezSignature();
                if (now == _freezSeen) return;
                _freezSeen = now;
                if (_link.IsConnected) _link.Send(MsgType.Status, CurrentState());
            };
        }
        _freezWatch.Start();
    }

    static string? FreezSignature() => Freez.Read() is { } f
        ? string.Join("|", f.State, f.Next, f.Setup, f.SetupMessage, f.Note)
        : null;

    void Reply(string command, bool ok, string? message) =>
        _link.Send(MsgType.Result, new ResultPayload { Command = command, Ok = ok, Message = message });

    /// <summary>
    /// Priority: the teacher's screen, then a quiz, then the lock screen; whatever was hidden comes back afterwards.
    /// </summary>
    void ApplyState()
    {
        bool viewing = ViewingAny;
        _viewingNow = viewing;
        if (_locked && !viewing && _quiz is null)
            _lockScreen.Show(_lockInfo, ImageFor(_lockInfo));
        else
            _lockScreen.Hide();
        Restrictions.Apply(_state.Restrictions, locked: _lockScreen.IsShown, _classKey);

        if (_quiz is not null) _quiz.Visibility = viewing ? Visibility.Hidden : Visibility.Visible;
        // Not over the teacher's screen, a quiz or the lock screen (it would cover them, or be the only thing usable).
        if (_todo is not null) _todo.Visibility = viewing || _quiz is not null || _lockScreen.IsShown ? Visibility.Hidden : Visibility.Visible;

        if (viewing && _allowClose && !_closedByStudent)
        {
            if (_closeButton is null)
            {
                _closeButton = new CloseShareButton();
                _closeButton.Clicked += CloseShareByStudent;
            }
            if (!_closeButton.IsVisible) _closeButton.Show();
        }
        else _closeButton?.Hide();

        if (_replayButton is null && !_shareActive && _recording.HasReplay)
        {
            _replayButton = new ReplayButton(_recording.Seconds);
            _replayButton.Clicked += OpenReplay;
            _replayButton.Show();
            Log.Info($"Share replay offered ({_recording.Seconds:0} s)");
        }
        if (_replayButton is not null)
            _replayButton.Visibility = viewing || _quiz is not null || _lockScreen.IsShown || _replayPlayer.IsOpen
                ? Visibility.Hidden : Visibility.Visible;
        InputBlocker.Active = viewing || (_locked && _quiz is null);
        InputBlocker.QuizMode = _quiz is not null && !viewing;
        _link.Send(MsgType.Status, CurrentState());
    }

    // ---------------------------------------------------------------- quiz

    void StartQuiz(QuizStartPayload quiz, bool nameDone = false)
    {
        CloseQuiz();
        _review?.Close(); // a new quiz: the last group's correction must not stay on the screen
        var w = new QuizWindow(quiz, nameDone);
        w.NameEntered += name =>
        {
            SendQuiz(quiz.QuizId, "name", MsgType.QuizName, new QuizNamePayload { QuizId = quiz.QuizId, Name = name });
            _link.Send(MsgType.Status, CurrentState()); // the name in the state too: a second way to the teacher
            Log.Info("Quiz: name typed and sent");
        };
        w.Answered += (question, answers) => SendQuiz(quiz.QuizId, "answer:" + question, MsgType.QuizAnswer, AnswerPayload(quiz.QuizId, question, answers));
        w.Submitted += timeUp => SendQuiz(quiz.QuizId, "submit", MsgType.QuizSubmit, new QuizSubmitPayload { QuizId = quiz.QuizId, TimeUp = timeUp });
        w.Viewing += question => _link.Send(MsgType.QuizAt, new QuizAtPayload { QuizId = quiz.QuizId, QuestionId = question });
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

    // ---------------------------------------------------------------- to-do list

    /// <summary>A new list, or the one shown edited by the teacher (same id: the ticks stay).</summary>
    void ShowTodo(TodoStartPayload list)
    {
        if (_todo is not null && _todo.Id == list.Id)
        {
            _todo.Update(list);
            Log.Info($"To-do list '{list.Title}' updated ({list.Tasks.Count} tasks)");
            SendTodoProgress();
            return;
        }
        CloseTodo();
        var w = new TodoWindow(list);
        w.Changed += _ => SendTodoProgress();
        w.Closed += (_, _) =>
        {
            if (_todo == w) _todo = null;
        };
        _todo = w;
        w.Show();
        Log.Info($"To-do list '{list.Title}' shown ({list.Tasks.Count} tasks, {list.Done.Count} already done)");
        SendTodoProgress();
    }

    void SendTodoProgress()
    {
        if (_todo is { } w) _link.Send(MsgType.TodoProgress, new TodoProgressPayload { Id = w.Id, Done = w.Done });
    }

    void CloseTodo()
    {
        var w = _todo;
        if (w is null) return;
        _todo = null;
        w.AllowClose = true;
        w.Close();
        Log.Info("To-do list closed by the teacher");
    }

    // ---------------------------------------------------------------- class registration

    void StartRegister(RegisterStartPayload request)
    {
        CloseRegister();
        var w = new RegisterWindow(request);
        w.NamesEntered += names =>
        {
            _registered = new RegisterNamesPayload { Id = request.Id, Names = names };
            _registeredAt = DateTime.Now;
            _registerAcked = false;
            _link.Send(MsgType.RegisterNames, _registered);
            _registerRetry.Start();
            Log.Info($"Registered: {string.Join(", ", names)}{(_link.IsConnected ? "" : " (not connected: sent when the teacher is back)")}");
        };
        w.Closed += (_, _) =>
        {
            if (_register == w) _register = null;
        };
        _register = w;
        w.Show();
        Native.ForceForeground(new System.Windows.Interop.WindowInteropHelper(w).Handle);
    }

    /// <summary>Teachers older than 1.3.18 never confirm: then the names go a few more times, which does no harm.</summary>
    void ResendNames()
    {
        var age = DateTime.Now - _registeredAt;
        if (_registered is null || _registerAcked || age > TimeSpan.FromMinutes(15))
        {
            _registerRetry.Stop();
            return;
        }
        if (age > TimeSpan.FromMinutes(3)) _registerRetry.Stop(); // then only after reconnecting
        _link.Send(MsgType.RegisterNames, _registered);
    }

    void CloseRegister()
    {
        var w = _register;
        if (w is null) return;
        _register = null;
        w.AllowClose = true;
        w.Close();
    }

    // ---------------------------------------------------------------- handing out the quiz reports

    ResultsWindow? _results;

    /// <summary>The same hand-out again (after a Wi-Fi drop): the page already shown stays, with what was typed.</summary>
    void ShowResults(ResultsStartPayload request)
    {
        if (_results is { } shown && shown.RequestId == request.Id)
        {
            if (shown.WindowState == WindowState.Minimized) shown.WindowState = WindowState.Normal;
            return;
        }
        CloseResults();
        var w = new ResultsWindow(request);
        w.Requested += (className, name) =>
        {
            _link.Send(MsgType.ResultsRequest, new ResultsRequestPayload { Id = request.Id, ClassName = className, Name = name });
            Log.Info($"Report asked for: {name} ({className})");
        };
        w.Closed += (_, _) => { if (_results == w) _results = null; };
        _results = w;
        w.Show();
        Native.ForceForeground(new System.Windows.Interop.WindowInteropHelper(w).Handle);
        Log.Info($"Results page shown: '{request.Title}', {request.Classes.Count} classes");
    }

    void CloseResults()
    {
        var w = _results;
        if (w is null) return;
        _results = null;
        w.AllowClose = true;
        w.Close();
        Log.Info("Results page closed by the teacher");
    }

    QuizReviewWindow? _review;

    /// <summary>The teacher's correction. The quiz screen of that quiz, already handed in, goes (it stays on top).</summary>
    void ShowReview(QuizReviewPayload review)
    {
        if (_quiz is { IsSubmitted: true } done && done.QuizId == review.QuizId) CloseQuiz();
        _review?.Close();
        var w = new QuizReviewWindow(review);
        w.Closed += (_, _) => { if (_review == w) _review = null; };
        _review = w;
        w.Show();
        Log.Info($"Quiz correction shown ({review.Questions.Count} questions, {review.Images.Count} pictures)");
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
        _link.Send(MsgType.QuizAt, new QuizAtPayload { QuizId = w.QuizId, QuestionId = w.CurrentQuestionId });
        if (w.StudentName is not null)
            SendQuiz(w.QuizId, "name", MsgType.QuizName, new QuizNamePayload { QuizId = w.QuizId, Name = w.StudentName });
        foreach (var a in w.Answers)
            SendQuiz(w.QuizId, "answer:" + a.Key, MsgType.QuizAnswer, AnswerPayload(w.QuizId, a.Key, a.Value));
        if (w.IsSubmitted)
            SendQuiz(w.QuizId, "submit", MsgType.QuizSubmit, new QuizSubmitPayload { QuizId = w.QuizId, TimeUp = w.TimedOut });
    }

    /// <summary>Numbers the message and keeps it until the teacher confirms that number.</summary>
    void SendQuiz(string quizId, string key, string type, object payload)
    {
        // Growing across agent restarts too: the teacher drops an answer numbered below one it already has.
        long seq = _quizSeq = Math.Max(_quizSeq + 1, DateTime.UtcNow.Ticks);
        switch (payload)
        {
            case QuizNamePayload n: n.Seq = seq; break;
            case QuizAnswerPayload a: a.Seq = seq; break;
            case QuizSubmitPayload sub: sub.Seq = seq; break;
        }
        _link.Send(type, payload);
        if (!_ackedQuizzes.Contains(quizId)) return;
        _quizPending[quizId + "|" + key] = new PendingQuiz { QuizId = quizId, Type = type, Payload = payload, Seq = seq, Since = DateTime.Now, Sent = DateTime.Now };
        _quizRetry.Start();
    }

    void OnQuizAck(QuizAckPayload ack)
    {
        var done = _quizPending.Where(p => p.Value.QuizId == ack.QuizId && p.Value.Seq == ack.Seq).Select(p => p.Key).ToList();
        foreach (var key in done) _quizPending.Remove(key);
        if (_quizPending.Count == 0) _quizRetry.Stop();
    }

    /// <summary>
    /// Kept 2 hours (the teacher takes late answers for a quiz it ended that long ago).
    /// <paramref name="skipQuiz"/>: just sent again in full by <see cref="ResyncQuiz"/>.
    /// </summary>
    void RetryQuiz(string? skipQuiz = null)
    {
        foreach (var p in _quizPending.Where(p => DateTime.Now - p.Value.Since > TimeSpan.FromHours(2)).ToList())
            _quizPending.Remove(p.Key);
        if (_quizPending.Count == 0)
        {
            _quizRetry.Stop();
            return;
        }
        if (!_link.IsConnected) return;
        // Not those sent a moment ago: their confirmation is probably on its way.
        var again = _quizPending.Values.Where(p => p.QuizId != skipQuiz && (skipQuiz is not null || DateTime.Now - p.Sent > TimeSpan.FromSeconds(5)))
            .OrderBy(p => p.Seq).ToList();
        foreach (var p in again)
        {
            _link.Send(p.Type, p.Payload);
            p.Sent = DateTime.Now;
        }
        if (again.Count > 0) Log.Info($"Quiz: {again.Count} message(s) not confirmed by the teacher yet, sent again");
    }

    /// <summary>Every answer ticked, plus the first one alone for teachers older than 1.3.0.</summary>
    static QuizAnswerPayload AnswerPayload(string quizId, string question, List<string> answers) => new()
    {
        QuizId = quizId, QuestionId = question, AnswerId = answers.FirstOrDefault() ?? "", AnswerIds = new List<string>(answers),
    };

    string? ImageFor(LockPayload info) =>
        info.ImageHash is not null && info.ImageHash == _state.LockImageHash && File.Exists(LocalState.LockImagePath)
            ? LocalState.LockImagePath
            : null;

    string? CachedLockImage() =>
        _state.LockImageHash is not null && File.Exists(LocalState.LockImagePath) ? LocalState.LockImagePath : null;

    void SaveLockImage(LockImagePayload image)
    {
        var bytes = Convert.FromBase64String(image.Data);
        if (Crypto.Sha256Hex(bytes) != image.Hash) throw new InvalidDataException("Lock image hash mismatch");
        Directory.CreateDirectory(AppPaths.LocalDir);
        File.WriteAllBytes(LocalState.LockImagePath, bytes);
        _state.LockImageHash = image.Hash;
        _state.Save();
        _lockScreen.Prepare(LocalState.LockImagePath);
    }

    /// <summary>If the teacher PC disappears (crash, end of lesson) students must not stay locked forever.</summary>
    void CheckAutoUnlock()
    {
        if (_disconnectedSince is null || _config.AutoUnlockMinutes <= 0) return;
        if (!_locked && !ViewingAny && _quiz is null) return;
        if (DateTime.Now - _disconnectedSince < TimeSpan.FromMinutes(_config.AutoUnlockMinutes)) return;

        Log.Info("Teacher unreachable for too long: unlocking");
        _locked = false;
        CloseQuiz();
        EndShare();
        ApplyState();
    }

    bool _rejectionShown;

    /// <summary>
    /// Some PCs were installed with a password nobody remembers: no old password is asked, but the new one must be
    /// the teacher's (checked against its signed beacon), so a student cannot use this to leave the class.
    /// </summary>
    void OnSendFileRequested()
    {
        if (!_link.IsConnected || _link.TeacherAddress is null)
        {
            SendToIntegration.ShowError(L.T("غير متصل بالأستاذ حالياً — تأكد من الاتصال ثم أعد المحاولة."));
            return;
        }
        var dlg = new OpenFileDialog
        {
            Title = L.T("إرسال ملفات إلى الأستاذ"),
            Multiselect = true,
            Filter = L.T("كل الملفات|*.*"),
        };
        if (dlg.ShowDialog() != true || dlg.FileNames.Length == 0) return;
        var err = _fileSender.StartSend(dlg.FileNames);
        if (err is not null) SendToIntegration.ShowError(err);
    }

    void OnPasswordFix()
    {
        if (!_link.PasswordRejected) return;
        var password = PasswordPrompt.Ask(L.T("كلمة سر القسم"), L.T("اكتب كلمة سر القسم كما هي في برنامج الأستاذ:"));
        if (string.IsNullOrEmpty(password)) return;
        var matches = _link.MatchesTeacher(password!);
        if (matches == false)
        {
            MsgBox.Show(null, L.T("هذه ليست كلمة سر الأستاذ."), L.AppName, MessageBoxButton.OK, MessageBoxImage.Warning,
                MessageBoxResult.OK);
            return;
        }
        if (matches is null) Log.Info("No teacher beacon heard: saving the class password unchecked");

        try
        {
            _class.ClassPassword = password!;
            _class.Save();
        }
        catch (Exception ex)
        {
            Log.Error("Saving the class password failed", ex);
            MsgBox.Show(null, L.T("تعذر حفظ كلمة السر: ") + ex.Message, L.AppName, MessageBoxButton.OK, MessageBoxImage.Error,
                MessageBoxResult.OK);
            return;
        }
        Log.Info("Class password changed from the tray");
        _classKey = Crypto.DeriveClassKey(password);
        Restrictions.Apply(_state.Restrictions, locked: _lockScreen.IsShown, _classKey);
        _tray.SetPasswordFix(false);
        _tray.SetStatus(L.T("جارٍ الاتصال بالأستاذ..."), false);
        _link.SetKey(_classKey);
    }

    void OnExitRequested()
    {
        var password = PasswordPrompt.Ask(L.T("خروج"), L.T("أدخل كلمة سر القسم لإغلاق برنامج التلميذ:"));
        if (password is null) return;
        if (password != _class.ClassPassword)
        {
            MsgBox.Show(null, L.T("كلمة السر غير صحيحة."), L.AppName, MessageBoxButton.OK, MessageBoxImage.Warning,
                MessageBoxResult.OK);
            return;
        }
        try
        {
            using (Registry.CurrentUser.CreateSubKey(ExitedKey, RegistryKeyPermissionCheck.Default, RegistryOptions.Volatile)) { }
        }
        catch (Exception ex)
        {
            Log.Error("Could not mark the agent as closed", ex);
        }
        Log.Info("Closed with the class password: not restarted until the next sign-in");
        Shutdown();
    }

    /// <summary>
    /// Set when the agent is closed with the class password, so the task's every-minute watchdog does not start it
    /// again. Volatile: Windows forgets it at sign-out and restart, when the logon trigger starts the agent normally.
    /// </summary>
    const string ExitedKey = @"Software\TeacherHelper\StudentExited";

    /// <summary>
    /// One agent per session. At sign-in the task (administrator, for administrator accounts) and the "Run" entry
    /// (never elevated) both start one; the administrator agent must win, or remote updates fail on that PC. An
    /// administrator agent therefore replaces a normal one that got there first; it never replaces another
    /// administrator agent. <paramref name="replaced"/>: agents closed for that.
    /// </summary>
    bool TakeInstance(out int replaced)
    {
        replaced = 0;
        if (ShellLauncher.IsElevated && !TryMutex(AdminInstanceMutex, out _adminMutex)) return false;
        if (TryMutex(InstanceMutex, out _mutex)) return true;
        if (!ShellLauncher.IsElevated) return false;

        using var me = Process.GetCurrentProcess();
        foreach (var other in Process.GetProcessesByName("TeacherHelper.Student"))
        {
            using (other)
            {
                if (other.Id == me.Id || other.SessionId != me.SessionId) continue;
                try
                {
                    other.Kill();
                    other.WaitForExit(3000);
                    replaced++;
                }
                catch { } // exited meanwhile
            }
        }
        for (int i = 0; i < 10; i++)
        {
            if (TryMutex(InstanceMutex, out _mutex)) return true;
            Thread.Sleep(300);
        }
        return false;
    }

    /// <summary>One line in this user's startup.log (kept short: the oldest half goes beyond 64 KB).</summary>
    static void StartupLog(string text)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LocalDir);
            var path = Path.Combine(AppPaths.LocalDir, "startup.log");
            if (File.Exists(path) && new FileInfo(path).Length > 64 * 1024)
            {
                var lines = File.ReadAllLines(path);
                File.WriteAllLines(path, lines.Skip(lines.Length / 2));
            }
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}");
        }
        catch
        {
            // Diagnostics only.
        }
    }

    /// <summary>Creates and owns the named mutex; false when it already exists (or may not even be opened).</summary>
    static bool TryMutex(string name, out Mutex? mutex)
    {
        mutex = null;
        try
        {
            var m = new Mutex(true, name, out bool created);
            if (created)
            {
                mutex = m;
                return true;
            }
            m.Dispose();
        }
        catch (UnauthorizedAccessException)
        {
            // Created by the administrator agent: a normal start may not even open it.
        }
        return false;
    }

    static bool ExitedThisSession
    {
        get
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(ExitedKey);
                return k is not null;
            }
            catch { return false; }
        }
    }
}
