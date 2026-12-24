using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows.Threading;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>Holds the classroom state and implements every toolbar action.</summary>
public sealed partial class TeacherController : ObservableObject
{
    readonly Dispatcher _ui;
    readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    readonly DispatcherTimer _thumbTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly QuizSessionStore _quizStore = new();
    readonly DispatcherTimer _quizSaveTimer = new() { Interval = QuizSessionStore.SaveInterval };
    bool _quizDirty;
    readonly ScreenCaster _caster = new();
    /// <summary>Experimental: the screen through RDP instead of FFmpeg when <see cref="TeacherSettings.ShareMethod"/> is "rdp".</summary>
    readonly RdpSharer _rdp = new();
    readonly CursorCaster _cursor = new();
    /// <summary>Per viewing PC: pointer shapes it already has, last position sent.</summary>
    readonly Dictionary<StudentItem, CursorPeer> _cursorPeers = new();
    int _cursorQueued;
    /// <summary>The running share sends the mouse pointer apart from the video.</summary>
    bool _separateCursor;
    /// <summary>The running share shows this student's screen (relayed from the viewer) instead of the teacher's.</summary>
    StudentItem? _exhibit;
    readonly FileServer _files = new();
    readonly StudentViewer _viewer;
    StudentViewWindow? _viewWindow;
    ClassServer? _server;
    int _thumbWidth;
    string? _lockImageHash;
    string? _lockImageData; // base64

    /// <summary>One lock picture upload at a time: the Wi-Fi is shared by all PCs.</summary>
    readonly SemaphoreSlim _lockImageGate = new(1, 1);
    bool _isSharing, _detecting;
    string _activity = "";

    public TeacherController(Dispatcher ui)
    {
        _ui = ui;
        Settings = TeacherSettings.Load();
        StudentItem.IdleThresholdSeconds = Settings.IdleMinutes * 60;
        _viewer = new StudentViewer(ui);
        _viewer.FirstFrame += () => _viewWindow?.OnFirstFrame();
        _viewer.Ended += message =>
        {
            if (message is not null) _viewWindow?.OnEnded(message);
            if (_exhibit is not null) _ = StopShareAsync();
        };
        _viewer.Tap = (source, data, count) => _caster.Push(source, data, count);
        LoadLockImage();
        foreach (var known in Settings.Students)
        {
            Insert(new StudentItem(known.PcName, known.Mac)
            {
                Seat = known.Seat, Alias = known.Alias, Ip = known.LastIp, User = known.LastUser, LastSeen = known.LastSeen,
                RoomX = known.RoomX, RoomY = known.RoomY,
            });
        }
        _thumbWidth = ThumbWidth;
        LoadTodo();
        LoadQuiz();
        UpdateCurrentClass();
        _quizSaveTimer.Tick += (_, _) =>
        {
            if (Quiz is not null && _quizDirty) SaveQuizAsync();
        };
        _statusTimer.Tick += (_, _) =>
        {
            ExpireWrongPasswords();
            RefreshTodo();
            UpdateCurrentClass();
            CheckQuizSync();
            RefreshStatus();
        };
        // Zooming changes the tile size: ask for sharper / smaller thumbnails once the zoom settles.
        _thumbTimer.Tick += (_, _) =>
        {
            _thumbTimer.Stop();
            if (ThumbWidth == _thumbWidth) return;
            _thumbWidth = ThumbWidth;
            ApplyThumbnails();
        };
        _caster.Crashed += error => _ui.BeginInvoke(new Action(() => OnCasterCrashed(error)));
        _cursor.ShowClicks = () => Settings.ShowClicks;
        // 30 times a second at most: one pending call on the UI thread, which sends the latest position.
        _cursor.Changed += () =>
        {
            if (Interlocked.Exchange(ref _cursorQueued, 1) == 0) _ui.BeginInvoke(new Action(SendCursor));
        };
    }

    public ObservableCollection<StudentItem> Students { get; } = new();
    public TeacherSettings Settings { get; }

    public double TileWidth
    {
        get => Settings.TileWidth;
        set
        {
            var v = Math.Max(140, Math.Min(420, value));
            if (v == Settings.TileWidth) return;
            Settings.TileWidth = v;
            Raise(nameof(TileWidth), nameof(TileHeight));
            _thumbTimer.Stop();
            _thumbTimer.Start();
        }
    }

    public double TileHeight => Math.Round(TileWidth * 0.6);

    /// <summary>Thumbnail width asked from the students: the tile size, in steps of 80 px.</summary>
    int ThumbWidth => Math.Max(160, Math.Min(480, (int)Math.Ceiling(TileWidth / 80) * 80));

    public string SortBy
    {
        get => Settings.SortBy;
        set
        {
            if (value == Settings.SortBy) return;
            Settings.SortBy = value;
            Settings.SortDescending = false;
            Settings.Save();
            Resort();
            Raise(nameof(SortBy), nameof(SortDescending));
        }
    }

    public bool SortDescending => Settings.SortDescending;

    /// <summary>A column header of the details list: sort by it, or the other way round when it already is.</summary>
    public void SortByColumn(string key)
    {
        if (key == Settings.SortBy) Settings.SortDescending = !Settings.SortDescending;
        else
        {
            Settings.SortBy = key;
            Settings.SortDescending = false;
        }
        Settings.Save();
        Resort(); // also when nothing changed: idle minutes, programs... move all the time
        Raise(nameof(SortBy), nameof(SortDescending));
    }

    /// <summary>The quiz in progress (null when none).</summary>
    public QuizSession? Quiz { get; private set; }

    public bool IsSharing { get => _isSharing; private set => Set(ref _isSharing, value); }

    /// <summary>The student whose screen the class is seeing, or null (nothing shown, or the teacher's screen).</summary>
    public StudentItem? Exhibited { get => _exhibit; private set => Set(ref _exhibit, value); }

    /// <summary>Progress / result of the last action, shown in the status bar.</summary>
    public string Activity { get => _activity; set => Set(ref _activity, value); }

    public int OnlineCount => Students.Count(s => s.Online);
    public string CountText => L.T("المتصلون: {0} / {1}", OnlineCount, Students.Count);

    /// <summary>Students waiting for help (status bar).</summary>
    public int HelpCount => Students.Count(s => s.Online && s.HelpRaised);
    public string HelpText => HelpCount == 0 ? "" : L.T("طلبات المساعدة: {0}", HelpCount);

    /// <summary>PCs turned away lately because their class password differs from ours.</summary>
    public int WrongPasswordCount => Students.Count(s => s.State == StudentStateKind.WrongPassword);

    public string WrongPasswordText =>
        WrongPasswordCount == 0 ? ""
        : (WrongPasswordCount == 1 ? L.T("حاسوب واحد") : L.T("{0} حواسيب", WrongPasswordCount)) + L.T(" بكلمة سر قسم مختلفة")
          + (OnlineCount == 0 && WrongPasswordCount >= 2 ? L.T(" — ربما كلمة سرك هي المختلفة (الإعدادات)") : "");

    public string WrongPasswordHint => WrongPasswordCount == 0 ? "" : WrongPasswordNote
        + L.T("\n\nإذا كانت كل الحواسيب كذلك فالأرجح أن كلمة سر الأستاذ هي المختلفة: غيّرها من الإعدادات ← كلمة سر القسم ثم أعد تشغيل البرنامج.");

    static string WrongPasswordNote =>
        L.T("كلمة سر القسم على هذا الحاسوب تختلف عن كلمة سرك (ليست مشكلة جدار حماية). على حاسوب التلميذ: انقر بالزر الأيمن على أيقونة قاعتي قرب الساعة ← «إدخال كلمة سر القسم الصحيحة» واكتب كلمة سرك، أو أعد تثبيت برنامج التلميذ بكلمة السر الصحيحة.");

    /// <summary>The student retries every 30 s while turned away; without a new try for this long the tile is just offline.</summary>
    static readonly TimeSpan WrongPasswordExpiry = TimeSpan.FromSeconds(95);

    /// <summary>Networks reported by the students after "Scan" (item, its list).</summary>
    public event Action<StudentItem, List<WifiNetwork>>? WifiNetworksReceived;

    public string TeacherIps
    {
        get
        {
            var ips = NetUtil.LocalAddresses().Select(u => u.Address.ToString()).Distinct().ToList();
            return ips.Count == 0 ? L.T("لا توجد شبكة") : L.T("عنوان الأستاذ: ") + string.Join(L.T("، "), ips);
        }
    }

    public bool CasterOk => ScreenCaster.FfmpegPath is not null;

    public string CasterText =>
        ScreenCaster.FfmpegPath is null ? L.T("ffmpeg.exe غير موجود — أعد التثبيت")
        : _detecting ? L.T("فحص كرت الشاشة...")
        : L.T("عرض الشاشة: ") + EncoderLabel(Settings.Encoder) + (Settings.Multicast ? L.T(" · جماعي") : L.T(" · فردي"));

    static string EncoderLabel(string? encoder) => encoder switch
    {
        "h264_qsv" => "Intel Quick Sync",
        "h264_amf" => "AMD",
        "h264_nvenc" => "NVIDIA",
        _ => L.T("المعالج"),
    };

    /// <summary>Starts listening; <paramref name="portWait"/>: how long to retry while the port is still taken.</summary>
    public void Start(TimeSpan portWait)
    {
        RefreshStatus();
        _statusTimer.Start();
        _ = DetectHardwareAsync();
        _server = new ClassServer(Settings.ClassPassword ?? Defaults.ClassPassword, Settings.TeacherName, _ui);
        _server.SessionOpened += OnSessionOpened;
        _server.SessionClosed += OnSessionClosed;
        _server.WrongPassword += OnWrongPassword;
        _server.MessageReceived += OnMessage;
        _server.Start(portWait);
        if (Settings.AddonWake && Settings.WakeOnStart) _ = WakeAsync(Students.ToList(), quiet: true);
    }

    /// <summary>Wake-on-LAN to the PCs that are not connected (one packet set per MAC: seats share the PC).</summary>
    public async Task WakeAsync(IReadOnlyList<StudentItem> targets, bool quiet = false)
    {
        var macs = targets.Where(t => !t.Online && t.Mac is not null).Select(t => t.Mac).Distinct().ToList();
        if (macs.Count == 0)
        {
            if (!quiet) Activity = L.T("لا يوجد حاسوب مطفأ معروف العنوان (MAC) لتشغيله");
            return;
        }
        try
        {
            int sent = await WakeOnLan.WakeAsync(macs);
            Activity = L.T("أُرسل أمر التشغيل (Wake-on-LAN) إلى {0} حاسوب", sent);
        }
        catch (Exception ex)
        {
            Log.Error("Wake-on-LAN failed", ex);
            if (!quiet) Activity = L.T("تعذر إرسال أمر التشغيل: ") + ex.Message;
        }
    }

    public void Shutdown()
    {
        _cursor.Stop();
        _caster.Stop();
        _rdp.Stop();
        _viewer.Stop();
    }

    void RefreshStatus()
    {
        Raise(nameof(CasterText), nameof(CasterOk), nameof(TeacherIps), nameof(CountText), nameof(OnlineCount), nameof(HelpCount), nameof(HelpText),
               nameof(WrongPasswordCount), nameof(WrongPasswordText), nameof(WrongPasswordHint), nameof(SentFilesSummary));
        RefreshHighlights();
    }

    static readonly Version? TeacherVersion = Assembly.GetExecutingAssembly().GetName().Version is { } tv
        ? new Version(tv.Major, tv.Minor, Math.Max(0, tv.Build)) : null;

    /// <summary>Share of the PCs in use that must be on one program before the others stand out.</summary>
    const double CommonAppShare = 0.8;

    /// <summary>
    /// Marks the PCs worth a look: an older student program than the newest one known (this teacher's own version, or
    /// a newer student), and a different program than the one 80 % of the PCs in use have in front.
    /// </summary>
    void RefreshHighlights()
    {
        var newest = TeacherVersion;
        foreach (var s in Students)
            if (System.Version.TryParse(s.Version ?? "", out var v) && (newest is null || v > newest)) newest = v;
        foreach (var s in Students)
        {
            bool old = newest is not null && System.Version.TryParse(s.Version ?? "", out var v) && v < newest;
            s.NewestVersion = old ? newest!.ToString(3) : null;
            s.OldVersion = old;
        }

        // Only PCs the student is using now: a locked or watching PC shows our own window (no program).
        var inUse = Students.Where(s => s.State == StudentStateKind.Online && !s.SeatStopped && !s.InQuiz && s.AppName is not null).ToList();
        var top = inUse.GroupBy(s => s.AppName!, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).FirstOrDefault();
        string? common = inUse.Count >= 3 && top is not null && top.Count() >= CommonAppShare * inUse.Count ? top.Key : null;
        foreach (var s in Students)
        {
            bool odd = common is not null && inUse.Contains(s) && !string.Equals(s.AppName, common, StringComparison.OrdinalIgnoreCase);
            s.CommonApp = odd ? common : null;
            s.OddApp = odd;
        }
    }

    /// <summary>Once per PC: pick the hardware encoder and capture method (a few seconds, in the background).</summary>
    async Task DetectHardwareAsync()
    {
        if (ScreenCaster.FfmpegPath is null || Settings.Encoder is not null) return;
        _detecting = true;
        RefreshStatus();
        var found = await Task.Run(ScreenCaster.Detect);
        Settings.Encoder ??= found.Encoder;
        Settings.Capture ??= found.Capture;
        Settings.Save();
        _detecting = false;
        RefreshStatus();
    }

    // ---------------------------------------------------------------- lock

    /// <param name="text">For this lock only; null: the text in the settings.</param>
    public async Task LockAsync(IReadOnlyList<StudentItem> targets, string? text = null)
    {
        foreach (var t in targets)
        {
            t.DesiredLocked = true;
            t.LockText = text;
        }
        await Task.WhenAll(targets.Where(t => t.Online).Select(SendLockAsync));
        Activity = L.T("تم قفل {0} حاسوب", targets.Count(t => t.Online));
    }

    public async Task UnlockAsync(IReadOnlyList<StudentItem> targets)
    {
        foreach (var t in targets) t.DesiredLocked = false;
        await Task.WhenAll(targets.Where(t => t.Online).Select(t => Send(t, MsgType.Unlock)));
        Activity = L.T("تم فتح {0} حاسوب", targets.Count(t => t.Online));
    }

    /// <summary>The picture, the text or its size changed: the PCs locked now show it too.</summary>
    public void RefreshLocks()
    {
        foreach (var s in Students.Where(s => s.Online && s.DesiredLocked)) _ = SendLockAsync(s);
    }

    async Task SendLockAsync(StudentItem item)
    {
        // Locked at once; a PC that does not have the picture yet shows it as soon as it arrives.
        await Send(item, MsgType.Lock, new LockPayload
        {
            Text = item.LockText ?? Settings.LockText,
            FontSize = Settings.LockFontSize,
            ImageHash = _lockImageHash,
        });
        await SendLockImageAsync(item);
    }

    /// <summary>The background picture is sent once per PC and cached there (keeps the slow Wi-Fi free).</summary>
    async Task SendLockImageAsync(StudentItem item)
    {
        if (_lockImageHash is null || item.LockImageHash == _lockImageHash) return;
        await _lockImageGate.WaitAsync();
        try
        {
            var hash = _lockImageHash;
            var data = _lockImageData;
            if (hash is null || data is null || item.LockImageHash == hash || !item.Online) return;
            if (await Send(item, MsgType.LockImage, new LockImagePayload { Hash = hash, Data = data }))
                item.LockImageHash = hash;
        }
        finally
        {
            _lockImageGate.Release();
        }
    }

    /// <summary>Sent ahead of the first lock, a while after the PC connected (not in the rush of the class start).</summary>
    async Task PreloadLockImageAsync(StudentItem item)
    {
        if (_lockImageHash is null || item.LockImageHash == _lockImageHash) return;
        var session = item.Session;
        await Task.Delay(TimeSpan.FromSeconds(30));
        if (item.Session != session) return;
        try { await SendLockImageAsync(item); }
        catch (Exception ex) { Log.Error($"{item.PcLabel}: lock picture not sent", ex); }
    }

    public void LoadLockImage()
    {
        if (File.Exists(TeacherSettings.LockImagePath))
        {
            var bytes = File.ReadAllBytes(TeacherSettings.LockImagePath);
            _lockImageHash = Crypto.Sha256Hex(bytes);
            _lockImageData = Convert.ToBase64String(bytes);
        }
        else
        {
            _lockImageData = null;
            _lockImageHash = null;
        }
        foreach (var s in Students.Where(s => s.Online)) _ = PreloadLockImageAsync(s);
    }

    // ---------------------------------------------------------------- clean desktop

    public async Task CleanAsync(IReadOnlyList<StudentItem> targets)
    {
        var request = new CleanPayload
        {
            AlwaysClose = Settings.AlwaysClose.ToArray(),
            Protected = Settings.ProtectedApps.ToArray(),
        };
        var online = targets.Where(t => t.Online).ToList();
        await Task.WhenAll(online.Select(t => Send(t, MsgType.Clean, request)));
        if (Settings.LockAfterClean) await LockAsync(targets);
        Activity = L.T("تم إرسال أمر التنظيف إلى {0} حاسوب", online.Count);
    }

    // ---------------------------------------------------------------- list management

    public void Rename(StudentItem item, string? alias)
    {
        item.Alias = string.IsNullOrWhiteSpace(alias) ? null : alias!.Trim();
        Reposition(item);
        Remember(item);
    }

    // ---------------------------------------------------------------- big picture while the mouse is over a tile

    StudentItem? _previewing;

    /// <summary>A sharper picture, every second, from the PC under the mouse (null: back to normal).</summary>
    public void Preview(StudentItem? item)
    {
        if (item == _previewing) return;
        var previous = _previewing;
        _previewing = item;
        if (previous is not null && previous.Online && Settings.Thumbnails) _ = SendThumbStartAsync(previous);
        if (item is not null && item.Online && Settings.Thumbnails)
            _ = Send(item, MsgType.ThumbStart, new ThumbStartPayload { Width = 640, IntervalMs = 1000 });
    }

    public void Forget(StudentItem item)
    {
        if (item.Online) return;
        Students.Remove(item);
        Settings.Students.RemoveAll(k => Same(k, item));
        Settings.Save();
        Raise(nameof(CountText));
    }

    // ---------------------------------------------------------------- run / power

    /// <summary>
    /// <paramref name="adminUser"/> / <paramref name="adminPassword"/>: for a command with administrator rights on PCs
    /// that have neither an administrator account nor the teacher key; used once, kept nowhere.
    /// </summary>
    public async Task RunAsync(IReadOnlyList<StudentItem> targets, RunPayload run, string? adminUser = null, string? adminPassword = null)
    {
        Settings.RecentRuns.RemoveAll(r => r.Kind == run.Kind && r.Target == run.Target && r.Arguments == run.Arguments && r.Admin == run.Admin);
        Settings.RecentRuns.Insert(0, run);
        if (Settings.RecentRuns.Count > 15) Settings.RecentRuns.RemoveRange(15, Settings.RecentRuns.Count - 15);
        Settings.Save();

        var online = targets.Where(t => t.Online).ToList();
        foreach (var t in online) t.Note = null;
        if (run.Admin && run.Kind == RunKind.Command)
        {
            await AdminRunAsync(online, run.Target, adminUser, adminPassword);
            return;
        }
        await Task.WhenAll(online.Select(t => Send(t, MsgType.Run, run)));
        Activity = L.T("تم التشغيل على {0} حاسوب", online.Count);
    }

    // ---------------------------------------------------------------- thumbnails

    /// <summary>The details list has no pictures: only the PC under the mouse sends some (big picture on hover).</summary>
    Task<bool> SendThumbStartAsync(StudentItem item) =>
        item == _previewing ? Send(item, MsgType.ThumbStart, new ThumbStartPayload { Width = 640, IntervalMs = 1000 })
        : Settings.DetailsView ? Send(item, MsgType.ThumbStop)
        : Send(item, MsgType.ThumbStart, new ThumbStartPayload { Width = ThumbWidth, IntervalMs = Math.Max(1, Settings.ThumbnailSeconds) * 1000 });

    /// <summary>After the setting, the zoom or the view changed: (re)start or stop the pictures on every PC.</summary>
    public void ApplyThumbnails()
    {
        foreach (var s in Students.Where(s => s.Online))
            _ = Settings.Thumbnails ? SendThumbStartAsync(s) : Send(s, MsgType.ThumbStop);
        // An old picture would show on hover before the fresh one comes.
        if (!Settings.Thumbnails || Settings.DetailsView)
            foreach (var s in Students) s.Thumbnail = null;
    }

    Task<bool> SendRestrictionsAsync(StudentItem item) =>
        Send(item, MsgType.Restrictions, new RestrictionsPayload
        {
            BlockCtrlAltDel = Settings.BlockCtrlAltDel,
            DisableTaskManager = Settings.DisableTaskManager,
            HideNetworkIcon = Settings.HideNetworkIcon,
            KeepAwake = Settings.KeepAwake,
            KeyboardsFrArOnly = Settings.KeyboardsAreFrenchArabic && Settings.KeyboardsRemoveOthers,
            KeyboardsAddFrAr = Settings.KeyboardsAreFrenchArabic && Settings.KeyboardsAddMissing,
            KeyboardsAllowed = Settings.AddonKeyboards && Settings.KeyboardsAllowed is { } keyboards ? keyboards.ToList() : new List<string>(),
            KeyboardsRemoveOthers = Settings.KeyboardsRemoveOthers,
            KeyboardsAddMissing = Settings.KeyboardsAddMissing,
            AllowedSsids = Settings.AllowedSsids.ToList(),
            WifiWarning = Settings.WifiWarning,
            WifiReturnSeconds = Settings.WifiReturnSeconds,
            BlockAirplaneMode = Settings.BlockAirplaneMode,
            ResolutionAddon = Settings.AddonResolution,
            Language = L.Lang,
        });

    // ---------------------------------------------------------------- Wi-Fi

    /// <summary>Asks every PC online for the networks it sees (answers arrive through <see cref="WifiNetworksReceived"/>).</summary>
    public int ScanWifi()
    {
        var online = Students.Where(s => s.Online).ToList();
        foreach (var s in online) _ = Send(s, MsgType.WifiScan);
        return online.Count;
    }

    void OnWifiEvent(StudentItem item, WifiEventPayload e)
    {
        var at = e.At.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        var from = string.IsNullOrEmpty(e.FromSsid) ? L.T("قطع الواي فاي") : L.T("غيّر الشبكة إلى «{0}»", e.FromSsid);
        item.Note = e.Returned ? L.T("{0} ({1}) — أُرجع تلقائياً", from, at) : L.T("{0} ({1}) — لم يُرجع", from, at);
        Activity = $"{item.DisplayName}: {item.Note}";
        Log.Info($"Wi-Fi event from {item.PcName}: from '{e.FromSsid}' at {e.At:O}, returned {e.Returned}");
    }

    // ---------------------------------------------------------------- help, idle

    void OnHelp(StudentItem item, bool raised)
    {
        bool wasRaised = item.HelpRaised;
        item.HelpRaised = raised;
        RefreshStatus();
        if (raised && !wasRaised)
        {
            Activity = L.T("{0} يطلب المساعدة", item.DisplayName);
            System.Media.SystemSounds.Asterisk.Play();
        }
    }

    /// <summary>The teacher helped: lower the hand on the student PC too.</summary>
    public void LowerHand(StudentItem item)
    {
        if (!item.HelpRaised) return;
        item.HelpRaised = false;
        _ = Send(item, MsgType.HelpRequest, new HelpPayload { Raised = false });
        RefreshStatus();
    }

    public void ApplyIdleThreshold()
    {
        StudentItem.IdleThresholdSeconds = Settings.IdleMinutes * 60;
        foreach (var s in Students) s.RaiseState();
    }
}
