using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows.Threading;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>Holds the classroom state and implements every toolbar action.</summary>
public sealed class TeacherController : ObservableObject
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

    // ---------------------------------------------------------------- connections

    void OnSessionOpened(StudentSession s)
    {
        var hello = s.Hello;
        var mac = NormalizeMac(hello.Mac);
        var candidates = new List<StudentItem>();
        var item = FindSeat(mac, hello.PcName, hello.User, out var seat, candidates);
        if (item?.Session is { Closed: false } live && live != s && OtherSession(live.Hello, hello))
        {
            // Two seats of a multiseat PC signed in with the same Windows account: both would claim this tile and
            // push each other off every 2 s. The one already here stays; the other is told to wait (30 s retries).
            Log.Info($"{item.PcLabel}: session {hello.Session} uses the same account ({hello.User}) as session {live.Hello.Session}; turned away");
            item.Note = DuplicateNotePrefix + $" ({hello.User}): " +
                        L.T("اجعل لكل مقعد حساباً خاصاً به، وإلا يظهر مقعد واحد فقط.");
            item.DuplicateAt = DateTime.Now;
            _ = TurnAwayAsync(s);
            return;
        }
        if (item is null)
        {
            item = new StudentItem(hello.PcName, mac) { Seat = seat };
            Insert(item);
        }
        else
        {
            item.PcName = hello.PcName; // renamed PC: same MAC, new name
            item.Mac ??= mac;
        }
        ApplyClassNames(item);

        if (item.Session is { } old && old != s)
        {
            Log.Info($"{item.PcLabel}: new connection from {hello.User} replaces the one from {old.Hello.User}");
            old.Close();
        }
        if (candidates.Count > 0 && !string.IsNullOrWhiteSpace(hello.User))
            SeatQuestionAsked?.Invoke(new SeatQuestion(s, item, hello.User.Trim(), item.User, item.LastSeen, candidates));
        item.Session = s;
        item.Ip = s.RemoteIp.ToString();
        item.User = hello.User;
        item.Version = hello.Version;
        item.Admin = hello.Admin;
        item.AdminKeyId = hello.AdminKeyId;
        item.Note = null;
        item.WrongPasswordAt = null;
        item.SeatStopped = false; // the agent reports it within 10 s (activity)
        CheckUpgrade(item);
        item.LastSeen = DateTime.Now;
        item.ApplyState(hello.State);
        item.Online = true;
        CheckFreez(item, hello.State);
        Remember(item);
        Reposition(item);
        RefreshStatus();
        Quiz?.RowFor(item)?.Refresh();

        _ = ReapplyAsync(item, hello.State);
    }

    void OnWrongPassword(HelloPayload? hello, System.Net.IPAddress ip)
    {
        var mac = NormalizeMac(hello?.Mac);
        var name = string.IsNullOrWhiteSpace(hello?.PcName) ? ip.ToString() : hello!.PcName;
        var item = (mac is null ? null : Students.FirstOrDefault(x => x.Mac == mac && SameUser(x.Seat, hello?.User))) ?? Find(mac, name);
        if (item is null)
        {
            item = new StudentItem(name, mac);
            Insert(item);
        }
        if (item.Online) return; // another connection of the same PC is fine (should not happen)
        item.Ip = ip.ToString();
        if (!string.IsNullOrEmpty(hello?.Version)) item.Version = hello!.Version;
        if (!string.IsNullOrEmpty(hello?.User)) item.User = hello!.User;
        item.LastSeen = DateTime.Now;
        item.WrongPasswordAt = DateTime.Now;
        item.Note = WrongPasswordNote;
        RefreshStatus();
    }

    void ExpireWrongPasswords()
    {
        foreach (var item in Students.Where(s => s.WrongPasswordAt is { } at && DateTime.Now - at > WrongPasswordExpiry))
        {
            item.WrongPasswordAt = null;
            if (item.Note == WrongPasswordNote) item.Note = null;
        }
        // The seat with the same account retries every 30 s: no try for a while means it is gone.
        foreach (var item in Students.Where(s => s.DuplicateAt is { } at && DateTime.Now - at > WrongPasswordExpiry))
        {
            item.DuplicateAt = null;
            if (item.Note?.StartsWith(DuplicateNotePrefix) == true) item.Note = null;
        }
    }

    /// <summary>
    /// The MAC address identifies a PC; the name is only used for PCs saved before MACs were recorded
    /// (two cloned PCs with the same name stay two tiles).
    /// </summary>
    StudentItem? Find(string? mac, string pcName) =>
        (mac is null ? null : Students.FirstOrDefault(x => x.Mac == mac))
        ?? Students.FirstOrDefault(x => (x.Mac is null || mac is null) && x.PcName.Equals(pcName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Like <see cref="Find"/>, but a multiseat PC (one computer, several screens and keyboards, one Windows user per
    /// seat, all with the same MAC) gets one tile per seat. A PC becomes multiseat when a second user connects while
    /// the first one is still connected; from then on each user of that MAC is a seat of its own.
    /// A seat tile stands for a screen, not for a user: another user signing in on a seat takes a seat tile of that PC
    /// that is offline (its user signed out) and keeps its name, group students and place on the room plan. Only when
    /// every seat tile is in use does a new one appear, so a PC has as many tiles as seats used at the same time.
    /// Returns null when a new tile is needed, with <paramref name="seat"/> the seat to give it.
    /// </summary>
    StudentItem? FindSeat(string? mac, string pcName, string? user, out string? seat, List<StudentItem> candidates)
    {
        seat = null;
        user = string.IsNullOrWhiteSpace(user) ? null : user!.Trim();
        var same = mac is null || user is null ? new List<StudentItem>() : Students.Where(x => x.Mac == mac).ToList();
        if (same.Count == 0) return Find(mac, pcName);

        // A seat tile now used by someone else is not this user's any more (they sit at another screen now).
        var free = same.Where(x => !x.Online || SameUser(x.User, user)).ToList();
        var mine = free.FirstOrDefault(x => SameUser(x.Seat, user))
                   ?? free.FirstOrDefault(x => x.Seat is not null && SameUser(x.User, user));
        if (mine is not null) return mine;

        // The teacher said which screen this user is on (the connection was moved there).
        if (_seatPins.TryGetValue(PinKey(mac!, user!), out var pin))
        {
            _seatPins.Remove(PinKey(mac!, user!));
            if (pin is null)
            {
                seat = NewSeatName(same, user!);
                return null;
            }
            if (Students.Contains(pin) && !pin.Online)
            {
                if (pin.Seat is null) MakeSeat(pin, string.IsNullOrWhiteSpace(pin.User) ? user! : pin.User!.Trim());
                return pin;
            }
        }

        var whole = same.FirstOrDefault(x => x.Seat is null);
        if (whole is not null)
        {
            if (whole.Online && !string.IsNullOrWhiteSpace(whole.User) && !SameUser(whole.User, user))
            {
                // Another user is already connected from this PC: multiseat. The tile it had becomes that user's seat.
                MakeSeat(whole, whole.User!.Trim());
            }
            else
            {
                if (same.Any(x => x.Seat is not null))
                {
                    // Multiseat PC: a guess, the teacher is asked. The tile is named after the user last seen on it.
                    candidates.Add(whole);
                    candidates.AddRange(Spares(same));
                    MakeSeat(whole, string.IsNullOrWhiteSpace(whole.User) ? user! : whole.User!.Trim());
                }
                return whole;
            }
        }

        // Another user on a seat whose user signed out: that seat's tile (the one seen last, usually the screen just
        // signed out of). It may be another screen, though: the teacher is asked.
        var spares = Spares(same);
        if (spares.Count > 0)
        {
            Log.Info($"{spares[0].PcLabel}: {user} signed in on a free seat (last user {spares[0].User}), asking the teacher");
            candidates.AddRange(spares);
            return spares[0];
        }

        // Every seat is in use: certainly another screen.
        seat = NewSeatName(same, user!);
        return null;
    }

    /// <summary>Offline seat tiles of a PC, last seen first. Not one in the running quiz: its answers belong to the student who sat there.</summary>
    List<StudentItem> Spares(List<StudentItem> same) =>
        same.Where(x => x.Seat is not null && !x.Online && x.DuplicateAt is null && Quiz?.RowFor(x) is null)
            .OrderByDescending(x => x.LastSeen ?? DateTime.MinValue).ToList();

    /// <summary>A seat name that differs from the others (this user's old seat may be in use by someone else now).</summary>
    static string NewSeatName(List<StudentItem> same, string user)
    {
        var name = user;
        for (int n = 2; same.Any(x => SameUser(x.Seat, name)); n++) name = user + " (" + n + ")";
        return name;
    }

    // ---- multiseat: which screen is a new user on? The guess is used at once, the teacher's answer moves it.

    /// <summary>The teacher's answer for the next connection of a user ("MAC|user"); null = a new screen.</summary>
    readonly Dictionary<string, StudentItem?> _seatPins = new();

    static string PinKey(string mac, string user) => mac + "|" + user.Trim().ToUpperInvariant();

    /// <summary>A student sent files to the teacher (student, folder saved into, saved file paths).</summary>
    public event Action<StudentItem, string, List<string>>? StudentFilesReceived;

    public bool AnyStudentSentFiles => Students.Any(s => s.HasSentFiles);

    public string SentFilesSummary
    {
        get
        {
            int sent = Students.Count(s => s.HasSentFiles);
            if (sent == 0) return "";
            int total = Students.Count(s => s.Online || s.HasSentFiles);
            return L.T("أرسل الملفات: {0} من {1}", sent, total);
        }
    }

    public bool AllowStudentFiles
    {
        get => Settings.AllowStudentFiles;
        set
        {
            if (Settings.AllowStudentFiles == value) return;
            Settings.AllowStudentFiles = value;
            Settings.Save();
            Raise(nameof(AllowStudentFiles));
            Activity = value ? L.T("استقبال ملفات التلاميذ: مفعّل") : L.T("استقبال ملفات التلاميذ: متوقف");
        }
    }

    static string TodayFolderName => DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    public void OpenStudentFilesFolder(StudentItem? student = null)
    {
        var baseDir = Settings.EffectiveStudentFilesFolder;
        var todayDir = Path.Combine(baseDir, TodayFolderName);
        var target = baseDir;
        if (student is not null)
        {
            var safe = SafeFolderName(student.DisplayName);
            var subToday = Path.Combine(todayDir, safe);
            var subBase = Path.Combine(baseDir, safe);
            if (Directory.Exists(subToday)) target = subToday;
            else if (Directory.Exists(subBase)) target = subBase;
            else if (Directory.Exists(todayDir)) target = todayDir;
        }
        else if (Directory.Exists(todayDir))
        {
            target = todayDir;
        }
        Directory.CreateDirectory(target);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{target}\"") { UseShellExecute = true });
    }

    public void ClearAllSentFiles()
    {
        foreach (var s in Students) s.ClearSentFiles();
        Raise(nameof(AnyStudentSentFiles), nameof(SentFilesSummary));
        Activity = L.T("تم مسح علامات إرسال الملفات");
    }

    /// <summary>A new user on a multiseat PC was put on a guessed seat: ask the teacher which screen it is.</summary>
    internal event Action<SeatQuestion>? SeatQuestionAsked;

    /// <summary>
    /// The teacher's answer (<paramref name="chosen"/> null = another screen, a new seat). A different seat than the
    /// guess: the guessed tile gets back its user, and the connection is closed so the agent comes back (in a second
    /// or two) with its real state onto the right tile.
    /// </summary>
    internal void AnswerSeat(SeatQuestion q, StudentItem? chosen)
    {
        if (q.Session.Closed || q.Provisional.Session != q.Session || chosen == q.Provisional) return;
        Log.Info($"{q.Provisional.PcLabel}: the teacher put {q.User} on {(chosen is null ? "a new seat" : chosen.PcLabel)}");
        _seatPins[PinKey(q.Provisional.Mac!, q.User)] = chosen;
        Detach(q.Provisional);
        q.Provisional.User = q.PreviousUser;
        q.Provisional.LastSeen = q.PreviousSeen;
        Remember(q.Provisional);
        q.Session.Close();
    }

    static string DuplicateNotePrefix => L.T("مقعدان على هذا الحاسوب يستعملان نفس حساب ويندوز");

    /// <summary>Another Windows session than the connection already open (0 = an agent before 1.3.8: unknown).</summary>
    static bool OtherSession(HelloPayload a, HelloPayload b) => a.Session != 0 && b.Session != 0 && a.Session != b.Session;

    static async Task TurnAwayAsync(StudentSession s)
    {
        try { await s.SendAsync(MsgType.Duplicate); }
        finally { s.Close(); }
    }

    static bool SameUser(string? a, string? b) =>
        a is not null && b is not null && a.Trim().Equals(b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>The whole-PC tile becomes one seat; the group students sitting at that PC follow it.</summary>
    void MakeSeat(StudentItem item, string seat)
    {
        var oldKey = item.SeatKey;
        var known = Settings.Students.FirstOrDefault(k => Same(k, item));
        item.Seat = seat;
        if (known is not null) known.Seat = seat;
        foreach (var student in Settings.Classes.SelectMany(c => c.Students).Where(s => s.Seat == oldKey))
            student.Seat = item.SeatKey;
        Log.Info($"{item.PcName} ({item.Mac}) is a multiseat PC: seat {seat}");
        Settings.Save();
        ApplyClassNames(item);
    }

    static string? NormalizeMac(string? mac)
    {
        var m = (mac ?? "").Trim().ToUpperInvariant().Replace(':', '-');
        return m.Replace("-", "").Trim('0').Length == 0 ? null : m;
    }

    static bool Same(KnownStudent k, StudentItem item) =>
        k.Mac is not null && item.Mac is not null
            ? k.Mac == item.Mac && string.Equals(k.Seat, item.Seat, StringComparison.OrdinalIgnoreCase)
            : k.PcName.Equals(item.PcName, StringComparison.OrdinalIgnoreCase);

    /// <summary>A PC that rebooted or lost Wi-Fi gets back the lock / screen share it should have.</summary>
    async Task ReapplyAsync(StudentItem item, StudentState state)
    {
        if (IsSharing && item.DesiredViewing)
            await SendShareAsync(item);
        else if (state.Viewing || state.ShareClosed)
            await Send(item, MsgType.ShareStop);

        if (item.DesiredLocked && !state.Locked)
            await SendLockAsync(item);
        else if (!item.DesiredLocked && state.Locked)
            await Send(item, MsgType.Unlock);

        await SendRestrictionsAsync(item);
        if (Settings.Thumbnails) await SendThumbStartAsync(item);
        if (AnyStudentSentFiles) item.SetShowPendingFiles(true);

        foreach (var offer in item.PendingFiles.Values.ToList())
            await SendOfferAsync(item, offer);
        if (item.PendingUpgrade is { } upgrade)
        {
            if (OtherSeatUpgrading(item)) item.Progress = OtherSeatText;
            else await SendUpgradeAsync(item, upgrade);
        }
        if (RegisterId is not null && _registerTargets.Contains(item)) await SendRegisterAsync(item);
        if (Results is { } results && results.Targets.Contains(item) && CanTakeResults(item))
            await Send(item, MsgType.ResultsStart, results.Payload);
        _ = PreloadLockImageAsync(item);

        // The to-do list: given back after a reboot with what was ticked; an ended or replaced one closes.
        if (Todo is { } todo && todo.Targets.Contains(item))
        {
            if (state.TodoId != todo.Id) await Send(item, MsgType.TodoStart, todo.PayloadFor(item));
        }
        else if (state.TodoId is { } oldTodo)
            await Send(item, MsgType.TodoStop, new TodoStopPayload { Id = oldTodo });

        // A seat of a multiseat PC that is taking the quiz, seen for the first time (or split from the PC's tile
        // during the quiz): the teacher sent the quiz to that PC, so this seat gets it too.
        if (Quiz is { } q && QuizRowFor(q, item) is { } seatRow) TakeReportedName(q, seatRow, state);

        // Off the Wi-Fi when the quiz ended: its answers come in first (the PC sends them again on connecting and keeps
        // them until confirmed), then the quiz closes there too.
        if (state.QuizId is { } shown && shown != Quiz?.Id && _endedQuizzes.Any(e => e.Id == shown))
            await Send(item, MsgType.QuizStop, new QuizSubmitPayload { QuizId = shown });

        // Taken out of the quiz while it was off: the quiz still shown there closes.
        if (Quiz is { } current && state.QuizId == current.Id && current.RowFor(item) is null)
            await Send(item, MsgType.QuizStop, new QuizSubmitPayload { QuizId = current.Id });

        // Rebooted during the quiz: give it back with the answers already given.
        if (Quiz is { } quiz && quiz.RowFor(item) is { Submitted: false } row)
        {
            if (state.QuizId != quiz.Id) await SendQuizStart(quiz, row);
            // Started by the teacher while this PC was off the Wi-Fi.
            else if (!quiz.Waiting && state.QuizWaiting) await SendQuizBegin(quiz, item);
            // Only the Wi-Fi dropped: time may have been added meanwhile.
            else if (quiz.EndsAt is not null) await Send(item, MsgType.QuizTime, new QuizTimePayload { QuizId = quiz.Id, SecondsLeft = quiz.SecondsLeft });
        }
    }

    void OnSessionClosed(StudentSession s)
    {
        var item = Students.FirstOrDefault(x => x.Session == s);
        if (item is null) return;
        Detach(item);
        item.LastSeen = DateTime.Now;
        Remember(item);
    }

    void Detach(StudentItem item)
    {
        item.Session = null;
        item.Online = false;
        if (_viewWindow?.Item == item)
        {
            _viewer.Stop();
            if (_exhibit == item) _ = StopShareAsync();
        }
        Quiz?.RowFor(item)?.Refresh();
        RefreshStatus();
    }

    void OnMessage(StudentSession s, Envelope env)
    {
        var item = Students.FirstOrDefault(x => x.Session == s);
        if (item is null) return;
        try
        {
            switch (env.T)
            {
                case MsgType.Status:
                    var reported = env.Data<StudentState>();
                    item.ApplyState(reported);
                    CheckFreez(item, reported);
                    if (Quiz is { } syncQuiz && QuizRowFor(syncQuiz, item) is { } syncRow)
                    {
                        TakeReportedName(syncQuiz, syncRow, reported);
                        CheckQuizSync(syncQuiz, syncRow);
                    }
                    RefreshStatus();
                    if (Settings.SortBy == StudentSort.State) Reposition(item);
                    break;
                case MsgType.HelpRequest:
                    OnHelp(item, env.Data<HelpPayload>().Raised);
                    break;
                case MsgType.Activity:
                    var activity = env.Data<ActivityPayload>();
                    item.IdleSeconds = activity.IdleSeconds;
                    var app = item.AppName;
                    item.ForegroundApp = activity.ForegroundApp;
                    item.SeatStopped = activity.Disconnected;
                    if (app != item.AppName)
                    {
                        RefreshHighlights();
                        if (Settings.SortBy == StudentSort.App) Reposition(item);
                    }
                    break;
                case MsgType.WifiNetworks:
                    WifiNetworksReceived?.Invoke(item, env.Data<WifiNetworksPayload>().Networks ?? new List<WifiNetwork>());
                    break;
                case MsgType.WifiEvent:
                    OnWifiEvent(item, env.Data<WifiEventPayload>());
                    break;
                case MsgType.Result:
                    var r = env.Data<ResultPayload>();
                    if (r.Command == MsgType.Input)
                    {
                        if (_viewWindow?.Item == item) _viewWindow.OnControlAnswer(r.Ok, r.Message);
                        break;
                    }
                    if (!r.Ok && r.Command == MsgType.ViewStart && _viewWindow?.Item == item)
                    {
                        _viewer.Stop();
                        _viewWindow.OnEnded(r.Message ?? L.T("تعذر عرض شاشة التلميذ"));
                    }
                    if (r.Command == MsgType.Upgrade) OnUpgradeResult(item, r);
                    if (r.Command == MsgType.FreezInstall) OnFreezInstallResult(item, r);
                    if (!r.Ok) item.Note = r.Message;
                    else if (r.Command is MsgType.ShareStart or MsgType.AdminRun or MsgType.Resolution) item.Note = r.Message;
                    break;
                case MsgType.NetTestResult:
                    NetTestResultReceived?.Invoke(item, env.Data<NetTestResultPayload>());
                    break;
                case MsgType.Thumbnail:
                    if (Settings.Thumbnails) item.Thumbnail = QuizImages.Decode(env.Data<ThumbnailPayload>().Data);
                    break;
                case MsgType.FileProgress:
                    OnFileProgress(item, env.Data<FileProgressPayload>());
                    break;
                case MsgType.StudentFileSend:
                    _ = OnStudentFileSendAsync(item, env.Data<StudentFileSendPayload>());
                    break;
                case MsgType.RegisterNames:
                    OnRegisterNames(item, env.Data<RegisterNamesPayload>());
                    break;
                case MsgType.TodoProgress:
                    OnTodoProgress(item, env.Data<TodoProgressPayload>());
                    break;
                case MsgType.ResultsRequest:
                    _ = OnResultsRequestAsync(item, env.Data<ResultsRequestPayload>());
                    break;
                case MsgType.QuizName:
                    var name = env.Data<QuizNamePayload>();
                    AckQuiz(item, name.QuizId, name.Seq);
                    if (QuizFor(name.QuizId, item, "name") is { } q1 && QuizRowFor(q1, item) is { } nameRow)
                    {
                        nameRow.Name = name.Name.Trim();
                        q1.Report.Changed(nameRow);
                        if (q1 == Quiz) _quizDirty = true;
                        OnQuizName(q1, nameRow);
                    }
                    else Log.Info($"{item.PcLabel}: quiz name '{name.Name}' for no quiz row of this PC (quiz {name.QuizId})");
                    break;
                case MsgType.QuizAt:
                    var at = env.Data<QuizAtPayload>();
                    if (QuizFor(at.QuizId, item, "position") is { } qAt && QuizRowFor(qAt, item) is { Submitted: false } atRow)
                        atRow.SetCurrent(at.QuestionId);
                    break;
                case MsgType.QuizAnswer:
                    var answer = env.Data<QuizAnswerPayload>();
                    AckQuiz(item, answer.QuizId, answer.Seq);
                    if (QuizFor(answer.QuizId, item, "answer") is { } q2 && QuizRowFor(q2, item) is { } answerRow && answerRow.IsNewest(answer.QuestionId, answer.Seq))
                    {
                        q2.Answer(answerRow, answer.QuestionId,
                            answer.AnswerIds ?? (answer.AnswerId.Length > 0 ? new List<string> { answer.AnswerId } : new List<string>()));
                        q2.Report.Changed(answerRow);
                        if (q2 == Quiz) _quizDirty = true;
                    }
                    break;
                case MsgType.QuizSubmit:
                    var submit = env.Data<QuizSubmitPayload>();
                    AckQuiz(item, submit.QuizId, submit.Seq);
                    if (QuizFor(submit.QuizId, item, "hand-in") is { } q3 && QuizRowFor(q3, item) is { } doneRow)
                    {
                        doneRow.TimedOut = submit.TimeUp;
                        if (!doneRow.Submitted) doneRow.SubmittedAt = DateTime.Now; // not again when resent after a Wi-Fi drop
                        doneRow.Submitted = true;
                        q3.Report.Changed(doneRow);
                        if (q3 == Quiz) _quizDirty = true;
                        if (q3.Quiz.ShowScore && q3 == Quiz)
                            _ = Send(item, MsgType.QuizScore, new QuizScorePayload
                            {
                                QuizId = q3.Id, Score = (int)doneRow.Score, Total = (int)doneRow.OutOf, Points = doneRow.Score, OutOf = doneRow.OutOf,
                            });
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Bad message {env.T} from {item.PcName}", ex);
        }
    }

    static Task<bool> Send(StudentItem item, string type, object? payload = null) =>
        item.Session?.SendAsync(type, payload) ?? Task.FromResult(false);

    void Insert(StudentItem item)
    {
        var order = StudentSort.For(Settings.SortBy, Settings.SortDescending);
        int i = 0;
        while (i < Students.Count && order.Compare(Students[i], item) < 0) i++;
        Students.Insert(i, item);
        Raise(nameof(CountText));
    }

    /// <summary>Moves (rather than remove + insert) so the tile keeps its selection.</summary>
    void Reposition(StudentItem item)
    {
        var order = StudentSort.For(Settings.SortBy, Settings.SortDescending);
        int from = Students.IndexOf(item), to = 0;
        for (int i = 0; i < Students.Count; i++)
            if (i != from && order.Compare(Students[i], item) < 0) to++;
        if (from >= 0 && from != to) Students.Move(from, to);
    }

    void Resort()
    {
        var sorted = Students.OrderBy(x => x, StudentSort.For(Settings.SortBy, Settings.SortDescending)).ToList();
        for (int i = 0; i < sorted.Count; i++)
        {
            int from = Students.IndexOf(sorted[i]);
            if (from != i) Students.Move(from, i);
        }
    }

    void Remember(StudentItem item)
    {
        var known = Settings.Students.FirstOrDefault(k => Same(k, item));
        if (known is null)
        {
            known = new KnownStudent();
            Settings.Students.Add(known);
        }
        known.PcName = item.PcName;
        known.Mac = item.Mac;
        known.Seat = item.Seat;
        known.Alias = item.Alias;
        known.LastIp = item.Ip;
        known.LastUser = item.User;
        known.LastSeen = item.LastSeen;
        known.RoomX = item.RoomX;
        known.RoomY = item.RoomY;
        Settings.Save();
    }

    // ---------------------------------------------------------------- lock

    public async Task LockAsync(IReadOnlyList<StudentItem> targets)
    {
        foreach (var t in targets) t.DesiredLocked = true;
        await Task.WhenAll(targets.Where(t => t.Online).Select(SendLockAsync));
        Activity = L.T("تم قفل {0} حاسوب", targets.Count(t => t.Online));
    }

    public async Task UnlockAsync(IReadOnlyList<StudentItem> targets)
    {
        foreach (var t in targets) t.DesiredLocked = false;
        await Task.WhenAll(targets.Where(t => t.Online).Select(t => Send(t, MsgType.Unlock)));
        Activity = L.T("تم فتح {0} حاسوب", targets.Count(t => t.Online));
    }

    async Task SendLockAsync(StudentItem item)
    {
        // Locked at once; a PC that does not have the picture yet shows it as soon as it arrives.
        await Send(item, MsgType.Lock, new LockPayload
        {
            Text = Settings.LockText,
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

    // ---------------------------------------------------------------- screen sharing

    /// <summary>Returns an error message, or null when sharing started.</summary>
    public async Task<string?> StartShareAsync(IReadOnlyList<StudentItem> targets)
    {
        if (Settings.UseRdp) return await StartRdpShareAsync(targets);
        if (ScreenCaster.FfmpegPath is null) return L.T("ffmpeg.exe غير موجود بجانب برنامج الأستاذ — أعد التثبيت.");
        _separateCursor = Settings.SeparateCursor && targets.Where(t => t.Online).All(CanDrawCursor);
        _cursorPeers.Clear();
        try
        {
            StartCaster();
        }
        catch (Exception ex)
        {
            Log.Error("Screen capture could not start", ex);
            return L.T("تعذر بدء التقاط الشاشة: ") + ex.Message;
        }

        ShareAllowClose = false; // every share starts locked
        IsSharing = true;
        foreach (var t in targets) t.DesiredViewing = true;
        var online = targets.Where(t => t.Online).ToList();
        await Task.WhenAll(online.Select(SendShareAsync));
        Activity = L.T("شاشتك معروضة على {0} حاسوب", online.Count);
        return null;
    }

    /// <summary>Experimental: the same share through the Windows Desktop Sharing API (RDP), see <see cref="RdpSharer"/>.</summary>
    async Task<string?> StartRdpShareAsync(IReadOnlyList<StudentItem> targets)
    {
        _separateCursor = false; // RDP draws the teacher's pointer itself
        _cursor.Stop();
        _cursorPeers.Clear();
        try
        {
            _rdp.Start(Settings.StreamSettings.BitrateKbps, Settings.Rdp8BitColor);
        }
        catch (Exception ex)
        {
            Log.Error("RDP share could not start", ex);
            return L.T("تعذر بدء العرض عبر RDP: ") + ex.Message;
        }

        ShareAllowClose = false; // every share starts locked
        IsSharing = true;
        foreach (var t in targets) t.DesiredViewing = true;
        var online = targets.Where(t => t.Online).ToList();
        await Task.WhenAll(online.Select(SendShareAsync));
        Activity = L.T("شاشتك معروضة على {0} حاسوب (RDP تجريبي)", online.Count);
        return null;
    }

    void StartCaster()
    {
        _caster.Start(Settings.StreamSettings, Settings.Multicast, Settings.Encoder ?? "libx264", Settings.Capture ?? "gdigrab",
            drawMouse: !_separateCursor);
        if (_separateCursor) _cursor.Start();
        else _cursor.Stop();
    }

    /// <summary>
    /// FFmpeg died while sharing (driver problem, screen mode change...): fall back to the safest settings
    /// (software encoder + GDI capture) and restart; students keep listening and resume by themselves.
    /// </summary>
    void OnCasterCrashed(string error)
    {
        if (!IsSharing) return;
        if (Settings.Encoder != "libx264" || Settings.Capture != "gdigrab")
        {
            Log.Info($"Falling back to libx264 + gdigrab after: {error}");
            Settings.Encoder = "libx264";
            Settings.Capture = "gdigrab";
            Settings.Save();
            RefreshStatus();
            try
            {
                StartCaster();
                return;
            }
            catch (Exception ex)
            {
                Log.Error("Restart failed", ex);
            }
        }
        Activity = L.T("توقف التقاط الشاشة: ") + error;
    }

    Task<bool> SendShareAsync(StudentItem item)
    {
        if (item.Session is null) return Task.FromResult(false);
        _cursorPeers[item] = new CursorPeer(); // a restarted student has lost the pointer shapes
        var screen = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
        return Send(item, MsgType.ShareStart, new SharePayload
        {
            Host = item.Session.LocalIp.ToString(),
            Token = _caster.Token,
            ForceUnicast = !Settings.Multicast,
            SeparateCursor = _separateCursor,
            ScreenWidth = _exhibit?.ScreenWidth ?? screen.Width,
            ScreenHeight = _exhibit?.ScreenHeight ?? screen.Height,
            RdpInvitation = _rdp.IsRunning ? _rdp.Invitation : null,
            RdpPassword = _rdp.IsRunning ? _rdp.Password : null,
            AllowClose = ShareAllowClose,
        });
    }

    /// <summary>The students may close the share in progress (reset to false at each new share).</summary>
    public bool ShareAllowClose { get; private set; }

    /// <summary>
    /// Allows or forbids closing the shared screen. Forbidding it again reopens the screen on the PCs that closed it
    /// (the student program does it by itself; it still knows the share).
    /// </summary>
    public async Task SetShareAllowCloseAsync(bool allow)
    {
        ShareAllowClose = allow;
        if (!IsSharing) return;
        var viewers = Students.Where(s => s.DesiredViewing && s.Online).ToList();
        await Task.WhenAll(viewers.Select(s => Send(s, MsgType.ShareAllowClose, new ShareAllowClosePayload { Allow = allow })));
        Activity = allow ? L.T("يمكن للتلاميذ الآن إغلاق العرض") : L.T("لم يعد إغلاق العرض مسموحاً: يعود العرض عند من أغلقه");
    }

    /// <summary>Removes the "watch the share again" button from these PCs (a new share replaces it anyway).</summary>
    public async Task ClearReplayAsync(IReadOnlyList<StudentItem> targets)
    {
        var online = targets.Where(t => t.Online).ToList();
        await Task.WhenAll(online.Select(t => Send(t, MsgType.ReplayClear)));
        Activity = L.T("أُزيل زر إعادة مشاهدة العرض من {0} حاسوب", online.Count);
    }

    // ---------------------------------------------------------------- mouse pointer while sharing

    /// <summary>Student programs before this version draw no pointer of their own.</summary>
    static readonly Version SeparateCursorSince = new(1, 3, 14);

    static bool CanDrawCursor(StudentItem s) => System.Version.TryParse(s.Version, out var v) && v >= SeparateCursorSince;

    public static string OldStudentsCursorNote =>
        L.T("بعض الحواسيب عليها برنامج تلميذ قديم: يبقى مؤشر الفأرة داخل الصورة. حدّث برنامج التلميذ لحركة أنعم.");

    /// <summary>The share in progress sends the pointer apart from the video.</summary>
    public bool SeparateCursorActive => IsSharing && _separateCursor;

    /// <summary>
    /// Turns the separate pointer on or off (saved). During a share the capture restarts and the students reopen the
    /// picture (about a second). Returns a note when it cannot be on (old student programs), else null.
    /// </summary>
    public async Task<string?> SetSeparateCursorAsync(bool on)
    {
        Settings.SeparateCursor = on;
        Settings.Save();
        if (!IsSharing || _exhibit is not null || _rdp.IsRunning) return null;

        var viewers = Students.Where(s => s.DesiredViewing && s.Online).ToList();
        bool wanted = on && viewers.All(CanDrawCursor);
        var note = on && !wanted ? OldStudentsCursorNote : null;
        if (wanted == _separateCursor) return note;

        _separateCursor = wanted;
        _cursorPeers.Clear();
        try
        {
            StartCaster();
        }
        catch (Exception ex)
        {
            Log.Error("Screen capture could not restart", ex);
            Activity = L.T("تعذر إعادة تشغيل التقاط الشاشة: ") + ex.Message;
            return note;
        }
        await Task.WhenAll(viewers.Select(SendShareAsync));
        return note;
    }

    void SendCursor()
    {
        Interlocked.Exchange(ref _cursorQueued, 0);
        if (!IsSharing || !_separateCursor) return;
        var current = _cursor.Current;
        foreach (var pair in _cursorPeers)
        {
            StudentItem item = pair.Key;
            CursorPeer peer = pair.Value;
            if (peer.Busy || ReferenceEquals(peer.Last, current) || !item.DesiredViewing || !item.Online) continue;
            _ = SendCursorAsync(item, peer, current);
        }
    }

    /// <summary>One message at a time per PC: a slow PC skips positions instead of piling them up.</summary>
    async Task SendCursorAsync(StudentItem item, CursorPeer peer, ShareCursorPayload p)
    {
        peer.Busy = true;
        try
        {
            if (p.Visible && !peer.Shapes.Contains(p.Shape) && _cursor.Shape(p.Shape) is { } shape)
            {
                if (!await Send(item, MsgType.ShareCursorShape, shape)) return;
                peer.Shapes.Add(p.Shape);
            }
            if (await Send(item, MsgType.ShareCursor, p)) peer.Last = p;
        }
        finally
        {
            peer.Busy = false;
        }
        // The pointer may have stopped moving while this was being sent: deliver where it stopped.
        if (!ReferenceEquals(_cursor.Current, p) && _cursorPeers.TryGetValue(item, out var same) && same == peer)
            SendCursor();
    }

    sealed class CursorPeer
    {
        public readonly HashSet<string> Shapes = new();
        public ShareCursorPayload? Last;
        public bool Busy;
    }

    /// <summary>
    /// Shows one student's screen to the other students: the teacher watches that PC (viewer window, control
    /// possible) and the student's stream, already compressed by its own FFmpeg, is relayed unchanged through the
    /// share (multicast / TCP relay), so the weak teacher PC compresses nothing. Closing the viewer ends it.
    /// Returns an error message, or null.
    /// </summary>
    public async Task<string?> ExhibitAsync(StudentItem item)
    {
        if (!item.Online || item.Session is null) return L.T("هذا الحاسوب غير متصل.");
        if (ScreenCaster.FfmpegPath is null) return L.T("ffmpeg.exe غير موجود — أعد تثبيت برنامج الأستاذ.");
        if (IsSharing) await StopShareAsync();

        _separateCursor = false; // the student's FFmpeg draws its pointer into the picture
        _cursor.Stop();
        _cursorPeers.Clear();
        try
        {
            _caster.StartRelay(Settings.Multicast, Settings.StreamSettings.BitrateKbps);
        }
        catch (Exception ex)
        {
            Log.Error("Relay could not start", ex);
            return L.T("تعذر بدء العرض: ") + ex.Message;
        }
        Exhibited = item;
        IsSharing = true;

        // The students listen first, so they catch the key frames the student's FFmpeg makes in its first second.
        var targets = Students.Where(s => s != item).ToList();
        foreach (var t in targets) t.DesiredViewing = true;
        var online = targets.Where(t => t.Online).ToList();
        await Task.WhenAll(online.Select(SendShareAsync));

        // A new stream with the class-wide share settings (the viewer alone asks for more), relayed to every PC.
        var error = await WatchAsync(item);
        if (error is not null)
        {
            Exhibited = null; // no second try at watching it
            await StopShareAsync();
            return error;
        }
        Log.Info($"Showing {item.PcLabel}'s screen to {online.Count} PCs");
        Activity = L.T("شاشة {0} معروضة على {1} حاسوب", item.DisplayName, online.Count);
        return null;
    }

    public async Task StopShareAsync()
    {
        var exhibit = _exhibit;
        Exhibited = null;
        IsSharing = false;
        ShareAllowClose = false;
        var viewers = Students.Where(s => s.DesiredViewing || s.Viewing).ToList();
        foreach (var s in viewers) s.DesiredViewing = false;
        await Task.WhenAll(viewers.Where(s => s.Online).Select(s => Send(s, MsgType.ShareStop)));
        _cursor.Stop();
        _cursorPeers.Clear();
        _caster.Stop();
        _rdp.Stop();
        Activity = L.T("توقف عرض الشاشة");
        // Still watching that PC: back to the sharper viewer stream.
        if (exhibit is not null && _viewWindow?.Item == exhibit && exhibit.Online) await WatchAsync(exhibit);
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

    // ---------------------------------------------------------------- groups: names on the tiles, attendance

    SchoolClass? _currentClass;
    string? _manualClassId;
    DateTime _manualUntil;

    /// <summary>The group in the lab now: the one the teacher picked, or the one whose hours are now.</summary>
    public SchoolClass? CurrentClass { get => _currentClass; private set { if (Set(ref _currentClass, value)) Raise(nameof(ClassText)); } }

    public string ClassText => CurrentClass is null ? "" : L.T("الفوج: ") + CurrentClass.Name;

    /// <summary>Picked by the teacher: null = by the timetable, "" = no group. Kept until the lesson ends (2 h at most).</summary>
    public string? ClassChoice
    {
        get => DateTime.Now < _manualUntil ? _manualClassId : null;
        set
        {
            _manualClassId = value;
            var cls = Settings.Classes.FirstOrDefault(c => c.Id == value);
            var slot = cls?.Slots.FirstOrDefault(s => s.Contains(DateTime.Now));
            _manualUntil = value is null ? DateTime.MinValue
                : slot is not null && ClassSlot.TryParseTime(slot.To, out int to) ? DateTime.Today.AddMinutes(to)
                : DateTime.Now.AddHours(2);
            Raise(nameof(ClassChoice));
            UpdateCurrentClass();
        }
    }

    /// <summary>Raised when the groups were edited (names, hours, students), for the dashboard's list.</summary>
    public event Action? ClassesChanged;

    public void OnClassesChanged()
    {
        Settings.Save();
        ClassesChanged?.Invoke();
        UpdateCurrentClass(force: true);
    }

    void UpdateCurrentClass(bool force = false)
    {
        var now = DateTime.Now;
        var choice = ClassChoice;
        var cls = choice is not null
            ? Settings.Classes.FirstOrDefault(c => c.Id == choice)
            : Settings.Classes.FirstOrDefault(c => c.IsOnAt(now));
        if (cls == CurrentClass && !force) return;
        CurrentClass = cls;
        foreach (var item in Students) ApplyClassNames(item);
        Resort();
    }

    /// <summary>The students of the current group at this PC (absent ones left out once attendance was taken).</summary>
    void ApplyClassNames(StudentItem item)
    {
        var cls = CurrentClass;
        if (cls is null)
        {
            item.StudentNames = null;
            return;
        }
        var here = cls.At(item.SeatKey, cls.CurrentRecord(DateTime.Now));
        item.StudentNames = here.Count == 0 ? null : string.Join(StudentItem.NameSeparator, here.Select(s => s.Name));
    }

    /// <summary>Saves the attendance of the lesson and the PCs the students sat at; the group becomes the current one.</summary>
    public void SaveAttendance(SchoolClass cls, IEnumerable<ClassStudent> present)
    {
        var ids = new HashSet<string>(present.Select(s => s.Id));
        var record = cls.CurrentRecord(DateTime.Now);
        if (record is null)
        {
            record = new AttendanceRecord();
            cls.Attendance.Add(record);
        }
        record.Present = cls.Students.Where(s => ids.Contains(s.Id)).Select(s => s.Id).ToList();
        record.Absent = cls.Students.Where(s => !ids.Contains(s.Id)).Select(s => s.Id).ToList();
        if (CurrentClass != cls) ClassChoice = cls.Id;
        OnClassesChanged();
        Activity = L.T("الحضور: {0} حاضر، {1} غائب ({2})", record.Present.Count, record.Absent.Count, cls.Name);
    }

    // ---------------------------------------------------------------- groups: registration on the student PCs

    /// <summary>Registration going on (the "type your name" page is open on the PCs), or null.</summary>
    public string? RegisterId { get; private set; }
    public SchoolClass? RegisterClass { get; private set; }

    /// <summary>A PC sent names (the PC, the names) — already saved in <see cref="RegisterClass"/>.</summary>
    public event Action<StudentItem, List<string>>? RegisterNamesReceived;

    /// <summary>PCs asked to register; those that were off get the page when they connect.</summary>
    readonly HashSet<StudentItem> _registerTargets = new();

    public async Task<int> StartRegisterAsync(SchoolClass cls, IReadOnlyList<StudentItem> targets)
    {
        RegisterId = Crypto.NewNonce();
        RegisterClass = cls;
        _registrations[RegisterId] = cls;
        _registerTargets.Clear();
        foreach (var t in targets) _registerTargets.Add(t);
        var online = targets.Where(t => t.Online).ToList();
        Log.Info($"Registration for {cls.Name} started on {online.Count} of {targets.Count} PCs");
        await Task.WhenAll(online.Select(SendRegisterAsync));
        Activity = L.T("تسجيل التلاميذ ({0}) على {1} حاسوب", cls.Name, online.Count);
        return online.Count;
    }

    Task<bool> SendRegisterAsync(StudentItem item) =>
        RegisterId is not { } id || RegisterClass is not { } cls ? Task.FromResult(false)
        : Send(item, MsgType.RegisterStart, new RegisterStartPayload
        {
            Id = id,
            ClassName = cls.Name,
            MaxNames = 2,
            Names = cls.Students.Where(s => s.Seat == item.SeatKey).Select(s => s.Name).ToList(),
        });

    public async Task StopRegisterAsync()
    {
        var id = RegisterId;
        if (id is null) return;
        RegisterId = null;
        RegisterClass = null;
        _registerTargets.Clear();
        await Task.WhenAll(Students.Where(s => s.Online).Select(s => Send(s, MsgType.RegisterStop, new RegisterStopPayload { Id = id })));
    }

    /// <summary>
    /// Registrations of this session (id -> group): names that arrive after the teacher stopped (the "stop" or the
    /// names were held up by the Wi-Fi) still go to the right group.
    /// </summary>
    readonly Dictionary<string, SchoolClass> _registrations = new();

    void OnRegisterNames(StudentItem item, RegisterNamesPayload p)
    {
        // Always confirmed, even when not saved: the PC sends its names again until the teacher answers (1.3.18+).
        _ = Send(item, MsgType.RegisterAck, new RegisterStopPayload { Id = p.Id });
        if (!_registrations.TryGetValue(p.Id, out var cls) || !Settings.Classes.Contains(cls))
        {
            Log.Info($"{item.PcLabel}: names for an unknown registration ignored");
            return;
        }
        var names = (p.Names ?? new List<string>()).Select(n => n.Trim()).Where(n => n.Length > 0).Take(4).ToList();
        if (names.Count == 0) return;
        if (p.Id == RegisterId) _registerTargets.Remove(item); // answered: not asked again if it reconnects
        Log.Info($"{item.PcLabel}: registered {string.Join(" / ", names)} in {cls.Name}{(p.Id == RegisterId ? "" : " (after the registration ended)")}");
        // Students who left this PC for another one (or typed a name differently last time) stay in the group.
        cls.Register(item.SeatKey, names);
        if (CurrentClass != cls) ClassChoice = cls.Id;
        OnClassesChanged();
        RegisterNamesReceived?.Invoke(item, names);
        Activity = $"{item.PcLabel}: {string.Join(" / ", names)}";
    }

    /// <summary>"PC-5 (طاولة 3)" for a seat, for lists and exports.</summary>
    public string SeatName(string? seat)
    {
        if (seat is null) return "";
        var item = Students.FirstOrDefault(s => s.SeatKey == seat);
        return item?.PcLabel ?? (seat.StartsWith("pc:") ? seat.Substring(3) : seat);
    }

    // ---------------------------------------------------------------- room plan

    public void SaveRoomPositions()
    {
        foreach (var s in Students)
        {
            var known = Settings.Students.FirstOrDefault(k => Same(k, s));
            if (known is null) continue;
            known.RoomX = s.RoomX;
            known.RoomY = s.RoomY;
        }
        Settings.Save();
    }

    /// <summary>The teacher is dragging PCs to their places on the plan.</summary>
    public bool RoomEditing { get => _roomEditing; set => Set(ref _roomEditing, value); }
    bool _roomEditing;

    public bool DetailsView
    {
        get => Settings.DetailsView;
        set
        {
            if (value == Settings.DetailsView) return;
            Settings.DetailsView = value;
            if (value) Settings.RoomView = false;
            Settings.Save();
            ApplyThumbnails();
            Raise(nameof(DetailsView), nameof(RoomView));
        }
    }

    public bool RoomView
    {
        get => Settings.RoomView;
        set
        {
            if (value == Settings.RoomView) return;
            Settings.RoomView = value;
            if (value && Settings.DetailsView)
            {
                Settings.DetailsView = false;
                ApplyThumbnails();
            }
            Settings.Save();
            Raise(nameof(RoomView), nameof(DetailsView));
        }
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

    // ---------------------------------------------------------------- administrator actions (teacher key)

    /// <summary>Signed for that PC alone; the number only grows, so a PC refuses one it has seen.</summary>
    AdminRequest SignFor(StudentItem item, string kind, string command, string sha256 = "")
    {
        long seq = Math.Max(DateTime.UtcNow.Ticks, Settings.AdminSeq + 1); // a clock set back must not block requests
        Settings.AdminSeq = seq;
        var request = new AdminRequest { Kind = kind, Pc = item.PcName, Seq = seq, Command = command, Sha256 = sha256 };
        TeacherKey.Sign(request);
        return request;
    }

    /// <summary>Once per PC: on a multiseat PC through one seat, an administrator's if there is one.</summary>
    async Task AdminRunAsync(List<StudentItem> online, string command, string? user, string? password)
    {
        var sends = new List<Task<bool>>();
        int pcs = 0;
        foreach (var pc in online.GroupBy(t => t.Mac ?? t.PcName + "|" + t.Ip))
        {
            var seat = pc.OrderBy(t => t.Admin == AdminMode.Elevated ? 0 : t.Admin == AdminMode.Key ? 1 : 2).First();
            if (seat.Admin is null)
            {
                seat.Note = L.T("برنامج التلميذ على هذا الحاسوب قديم: حدّثه أولاً لتشغيل أوامر المسؤول");
                continue;
            }
            pcs++;
            sends.Add(Send(seat, MsgType.AdminRun, new AdminRunPayload
            {
                Command = command,
                Request = SignFor(seat, AdminKind.Command, command),
                User = seat.Admin == AdminMode.Elevated || string.IsNullOrWhiteSpace(user) ? null : user!.Trim(),
                Password = seat.Admin == AdminMode.Elevated || string.IsNullOrWhiteSpace(user) ? null : password,
            }));
        }
        Settings.Save();
        await Task.WhenAll(sends);
        Activity = L.T("أُرسل أمر المسؤول إلى {0} حاسوب", pcs);
    }

    public async Task PowerAsync(IReadOnlyList<StudentItem> targets, string action)
    {
        var online = targets.Where(t => t.Online).ToList();
        foreach (var t in online)
        {
            t.DesiredLocked = false; // nothing to re-apply when the PC comes back
            t.DesiredViewing = false;
        }
        await Task.WhenAll(online.Select(t => Send(t, MsgType.Power, new PowerPayload { Action = action })));
        var verb = action switch
        {
            PowerAction.Restart => L.T("إعادة تشغيل"),
            PowerAction.Logoff => L.T("تسجيل خروج"),
            _ => L.T("إيقاف تشغيل"),
        };
        Activity = L.T("{0} {1} حاسوب", verb, online.Count);
    }

    /// <summary>Screen resolution of the online PCs (0×0: native); each answers with the mode it took.</summary>
    public async Task SetResolutionAsync(IReadOnlyList<StudentItem> targets, int width, int height, bool keep)
    {
        var online = targets.Where(t => t.Online).ToList();
        var payload = new ResolutionPayload { Width = width, Height = height, Keep = keep };
        await Task.WhenAll(online.Select(t => Send(t, MsgType.Resolution, payload)));
        Activity = L.T("دقة الشاشة {0}{1}: {2} حاسوب", (width > 0 ? $"{width}×{height}" : L.T("الأصلية")), (keep ? L.T(" (مثبّتة)") : ""), online.Count);
    }

    /// <summary>Thaw (frozen=false) or re-freeze (frozen=true) Deep Freeze on the online PCs, then they restart.</summary>
    public async Task DeepFreezeAsync(IReadOnlyList<StudentItem> targets, bool frozen, string password)
    {
        var online = targets.Where(t => t.Online).ToList();
        foreach (var t in online)
        {
            t.DesiredLocked = false; // nothing to re-apply when the PC comes back
            t.DesiredViewing = false;
        }
        await Task.WhenAll(online.Select(t => Send(t, MsgType.DeepFreeze, new DeepFreezePayload { Frozen = frozen, Password = password })));
        Activity = L.T("{0} {1} حاسوب", (frozen ? L.T("إعادة التشغيل مع التجميد") : L.T("إعادة التشغيل بدون تجميد")), online.Count);
    }

    // ---------------------------------------------------------------- "تجميد قاعتي" (Freez, 1.3.66+)

    /// <summary>FreezSetup.exe, put next to this program by the teacher installer.</summary>
    public static string FreezSetupPath => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FreezSetup.exe");

    /// <summary>How the PC starts FreezSetup.exe (the SYSTEM task fills in %ProgramData%).</summary>
    const string FreezSetupArguments = @"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=""%ProgramData%\TeacherHelper\freez-setup.log""";

    /// <summary>First student agent that knows the "تجميد قاعتي" messages.</summary>
    const string FreezMinVersion = "1.3.66";

    /// <summary>PCs to uninstall from once they come back thawed (they were frozen when asked).</summary>
    readonly HashSet<string> _freezUninstall = new(StringComparer.OrdinalIgnoreCase);

    static bool AgentAtLeast(StudentItem item, string version) =>
        System.Version.TryParse(ShortVersion(item.Version), out var v) && v >= System.Version.Parse(version);

    sealed class FreezPc
    {
        public StudentItem Seat = null!;
        public List<StudentItem> All = null!;
    }

    /// <summary>One seat per PC: an administrator's first, then one holding this teacher's key.</summary>
    static IEnumerable<FreezPc> FreezSeats(IEnumerable<StudentItem> targets) =>
        targets.Where(t => t.Online).GroupBy(t => t.Mac ?? t.PcName + "|" + t.Ip).Select(pc =>
        {
            var all = pc.ToList();
            var seat = all.OrderBy(t => t.Admin == AdminMode.Elevated ? 0 : t.AdminKeyId == TeacherKey.Id ? 1 : 2).First();
            return new FreezPc { Seat = seat, All = all };
        });

    static string? SetupKey(StudentState? s) => s is null ? null : s.FreezSetup + "|" + s.FreezSetupMessage;

    /// <summary>
    /// Sends FreezSetup.exe to the online PCs and starts it, like a program update. Each PC then installs, reserves space
    /// on C:, freezes it and restarts by itself (twice on 64-bit Windows); its steps show on the tile until C: is frozen.
    /// </summary>
    public async Task<int> FreezInstallAsync(IReadOnlyList<StudentItem> targets, string setupPath)
    {
        var offer = _files.Offer(new[] { setupPath }, FileDestination.Desktop, overwrite: true); // the PC picks its own folder
        var sha = await Task.Run(() => Crypto.FileSha256(setupPath));
        var sends = new List<Task<bool>>();
        int pcs = 0;
        foreach (var pc in FreezSeats(targets))
        {
            var seat = pc.Seat;
            if (!AgentAtLeast(seat, FreezMinVersion))
            {
                seat.Note = L.T("برنامج التلميذ على هذا الحاسوب قديم: حدّثه أولاً ({0} أو أحدث)", FreezMinVersion);
                continue;
            }
            if (seat.Freez == "frozen")
            {
                seat.Note = L.T("✓ تجميد قاعتي مثبّت والحاسوب مجمّد");
                continue;
            }
            if (seat.Freez is null && seat.DeepFreeze is not null)
            {
                seat.Note = L.T("Deep Freeze مثبّت على هذا الحاسوب، فلا يُثبَّت عليه تجميد قاعتي");
                continue;
            }
            if (seat.Admin != AdminMode.Elevated && seat.AdminKeyId != TeacherKey.Id)
            {
                seat.Note = L.T("لا يمكن التثبيت عن بعد: حساب التلميذ ليس حساب مسؤول، وهذا الحاسوب لا يملك مفتاح الأستاذ");
                continue;
            }
            pcs++;
            seat.Note = null;
            seat.FreezInstallSent = true;
            seat.FreezInstallStarted = null;
            seat.FreezInstallBaseline = SetupKey(seat.Reported);
            seat.Progress = L.T("إرسال تجميد قاعتي...");
            var request = seat.Admin == AdminMode.Elevated ? null : SignFor(seat, AdminKind.Setup, FreezSetupArguments, sha);
            sends.Add(Send(seat, MsgType.FreezInstall, new UpgradePayload
            {
                Offer = OfferFor(seat.Session!, offer),
                Sha256 = sha,
                Request = request,
            }));
        }
        Settings.Save();
        await Task.WhenAll(sends);
        Activity = L.T("تثبيت تجميد قاعتي على {0} حاسوب", pcs);
        return pcs;
    }

    void OnFreezInstallResult(StudentItem item, ResultPayload r)
    {
        if (!item.FreezInstallSent) return;
        if (!r.Ok)
        {
            EndFreezInstall(item, r.Message ?? L.T("تعذّر تثبيت تجميد قاعتي"));
            return;
        }
        item.FreezInstallStarted = DateTime.UtcNow;
        item.Progress = L.T("تثبيت تجميد قاعتي...");
    }

    static void EndFreezInstall(StudentItem item, string? note)
    {
        item.FreezInstallSent = false;
        item.FreezInstallStarted = null;
        item.FreezInstallBaseline = null;
        item.Progress = null;
        if (note is not null) item.Note = note;
    }

    /// <summary>
    /// Freeze / thaw / thaw once (each followed by a restart), the panel password, or uninstall. A PC that is frozen is
    /// first restarted thawed and uninstalled when it comes back (<see cref="_freezUninstall"/>).
    /// </summary>
    public async Task FreezAsync(IReadOnlyList<StudentItem> targets, string action, int boots = 0, bool restart = false, string password = "")
    {
        var classKey = Crypto.DeriveClassKey(Settings.ClassPassword ?? Defaults.ClassPassword);
        var sends = new List<Task<bool>>();
        int pcs = 0;
        foreach (var pc in FreezSeats(targets))
        {
            var seat = pc.Seat;
            var all = pc.All;
            if (seat.Freez is null)
            {
                seat.Note = seat.DeepFreeze is not null ? L.T("هذا الحاسوب يستعمل Deep Freeze") : L.T("تجميد قاعتي غير مثبّت على هذا الحاسوب");
                continue;
            }
            if (!AgentAtLeast(seat, FreezMinVersion))
            {
                seat.Note = L.T("برنامج التلميذ على هذا الحاسوب قديم: حدّثه أولاً ({0} أو أحدث)", FreezMinVersion);
                continue;
            }
            string a = action;
            bool r = restart;
            if (action == FreezAction.Uninstall)
            {
                r = true;
                if (seat.Freez == "frozen")
                {
                    _freezUninstall.Add(seat.PcName);
                    a = FreezAction.Thaw;
                }
                else _freezUninstall.Remove(seat.PcName);
            }
            if (r)
            {
                foreach (var t in all)
                {
                    t.DesiredLocked = false; // nothing to re-apply when the PC comes back
                    t.DesiredViewing = false;
                }
            }
            pcs++;
            sends.Add(SendFreez(seat, a, boots, r, password, classKey));
        }
        Settings.Save();
        await Task.WhenAll(sends);
        Activity = action switch
        {
            FreezAction.Freeze => L.T("إعادة التشغيل مع التجميد"),
            FreezAction.Thaw => L.T("إعادة التشغيل بدون تجميد"),
            FreezAction.ThawOnce => L.T("إعادة تشغيل واحدة بدون تجميد"),
            FreezAction.Password => L.T("كلمة سر لوحة التجميد"),
            _ => L.T("إزالة تجميد قاعتي"),
        } + L.T(" (تجميد قاعتي): {0} حاسوب", pcs);
    }

    Task<bool> SendFreez(StudentItem seat, string action, int boots, bool restart, string password, byte[] classKey)
    {
        var tag = FreezPayload.PasswordTag(classKey, action, password);
        seat.FreezRequested = true;
        seat.Note = null;
        return Send(seat, MsgType.Freez, new FreezPayload
        {
            Action = action,
            Boots = boots,
            Restart = restart,
            Password = password,
            Request = SignFor(seat, AdminKind.Freez, FreezPayload.SignedCommand(action, boots, restart, tag)),
        });
    }

    /// <summary>On every hello and state: answers to requests, install progress, pending uninstalls.</summary>
    void CheckFreez(StudentItem item, StudentState? s)
    {
        if (s is null) return;

        if (s.FreezNote != item.FreezNoteSeen)
        {
            item.FreezNoteSeen = s.FreezNote;
            if (item.FreezRequested && s.FreezNote is { } answer)
            {
                item.FreezRequested = false;
                var parts = answer.Split(new[] { '|' }, 3);
                if (parts.Length == 3) item.Note = (parts[1] == "1" ? "✓ " : "") + L.T("تجميد قاعتي: ") + parts[2];
            }
        }

        if (s.Freez == "thawed" && item.Online && _freezUninstall.Remove(item.PcName))
        {
            _ = SendFreez(item, FreezAction.Uninstall, 0, true, "", Crypto.DeriveClassKey(Settings.ClassPassword ?? Defaults.ClassPassword));
            Settings.Save();
        }

        if (!item.FreezInstallSent) return;
        bool changed = SetupKey(s) != item.FreezInstallBaseline;
        bool waitedLong = item.FreezInstallStarted is { } started && DateTime.UtcNow - started > TimeSpan.FromMinutes(2);
        if (!changed && !waitedLong) return;
        switch (s.FreezSetup)
        {
            case "done" when s.Freez == "frozen":
                EndFreezInstall(item, L.T("✓ تجميد قاعتي مثبّت، والحاسوب مجمّد"));
                break;
            case "secure-boot":
                EndFreezInstall(item, L.T("تجميد قاعتي: عطّل Secure Boot في BIOS هذا الحاسوب ثم أعد التثبيت"));
                break;
            case "deep-freeze":
            case "error":
                EndFreezInstall(item, L.T("تجميد قاعتي: ") + (s.FreezSetupMessage ?? L.T("تعذّر التثبيت")));
                break;
            default:
                item.Progress = L.T("تجميد قاعتي: ") + (string.IsNullOrEmpty(s.FreezSetupMessage) ? L.T("جارٍ التثبيت...") : s.FreezSetupMessage);
                break;
        }
    }

    // ---------------------------------------------------------------- files

    /// <summary>Per file offer: the PCs it went to (their "received" tags stay until all of them are done).</summary>
    readonly Dictionary<string, List<StudentItem>> _fileSends = new();

    static string FilesReceivedText => L.T("✓ تم استلام الملفات");
    static string FilesExistedText => L.T("✓ الملفات موجودة مسبقاً");

    sealed class FileSend
    {
        public List<StudentItem> Targets = new();
        public List<string> Paths = new();
        public string Destination = "";
        public bool Overwrite, CloseUsers;
    }

    FileSend? _lastSend;

    static string FilesFailedPrefix => L.T("فشل إرسال الملفات");

    /// <summary>The PCs of the last sending that did not get the files.</summary>
    public List<StudentItem> FailedFileTargets() =>
        _lastSend?.Targets.Where(t => t.Note?.StartsWith(FilesFailedPrefix, StringComparison.Ordinal) == true).ToList() ?? new();

    /// <summary>Sends the last files again, only to the PCs that failed. Returns false when there is nothing to resend.</summary>
    public async Task<bool> ResendFailedFilesAsync()
    {
        var failed = FailedFileTargets();
        var last = _lastSend;
        if (last is null || failed.Count == 0) return false;
        await SendFilesAsync(failed, last.Paths, last.Destination, last.Overwrite, last.CloseUsers);
        return true;
    }

    public async Task SendFilesAsync(IReadOnlyList<StudentItem> targets, IReadOnlyList<string> paths, string destination, bool overwrite,
        bool closeUsers = false)
    {
        Activity = L.T("تجهيز الملفات...");
        _lastSend = new FileSend
        {
            Targets = targets.ToList(), Paths = paths.ToList(), Destination = destination, Overwrite = overwrite, CloseUsers = closeUsers,
        };
        // Reading a huge file twice (teacher and every PC) takes many minutes: TCP already guarantees the bytes and the
        // size is checked, so only files up to 1 GB are also verified by hash.
        var hashes = await Task.Run(() => paths.Select(p => new FileInfo(p).Length > 1L << 30 ? null : Crypto.FileSha256(p)).ToList());
        var offer = _files.Offer(paths, destination, overwrite, hashes);
        offer.CloseUsers = overwrite && closeUsers;
        _fileSends[offer.Id] = targets.ToList();
        foreach (var t in targets)
        {
            t.PendingFiles[offer.Id] = offer;
            t.Note = null;
            t.Progress = t.Online ? L.T("إرسال الملفات...") : L.T("الملفات في الانتظار (غير متصل)");
        }
        await Task.WhenAll(targets.Where(t => t.Online).Select(t => SendOfferAsync(t, offer)));
        long size = offer.Files.Sum(f => f.Size);
        Activity = L.T("إرسال {0} ملف ({1:0.#} م.ب) إلى {2} حاسوب", offer.Files.Count, size / 1048576.0, targets.Count);
    }

    Task<bool> SendOfferAsync(StudentItem item, FileOfferPayload offer)
    {
        if (item.Session is null) return Task.FromResult(false);
        return Send(item, MsgType.FileOffer, OfferFor(item.Session, offer));
    }

    static FileOfferPayload OfferFor(StudentSession session, FileOfferPayload offer) => new()
    {
        Id = offer.Id,
        Token = offer.Token,
        Host = session.LocalIp.ToString(), // the teacher address this PC can reach
        Port = offer.Port,
        Files = offer.Files,
        Destination = offer.Destination,
        Overwrite = offer.Overwrite,
        CloseUsers = offer.CloseUsers,
    };

    void OnFileProgress(StudentItem item, FileProgressPayload p)
    {
        if (OnResultsProgress(item, p)) return;
        if (item.PendingUpgrade?.Offer.Id == p.Id)
        {
            if (p.Error is not null) EndUpgrade(item, L.T("لم يُستلم التحديث: ") + p.Error);
            else item.Progress = p.Done ? L.T("تثبيت التحديث...") : L.T("تحميل التحديث {0}%", p.Percent);
            return;
        }
        if (!item.PendingFiles.TryGetValue(p.Id, out var offer)) return;
        if (p.Error is not null)
        {
            item.PendingFiles.Remove(p.Id);
            item.Progress = item.PendingFiles.Count > 0 ? item.Progress : null;
            item.Note = FilesFailedPrefix + ": " + p.Error;
            Log.Info($"{item.PcLabel}: files not received: {p.Error}");
        }
        else if (p.Done)
        {
            item.PendingFiles.Remove(p.Id);
            if (item.PendingFiles.Count == 0)
            {
                item.Progress = p.Existed >= offer.Files.Count ? FilesExistedText
                    : p.Existed > 0 ? L.T("{0} ({1} منها موجودة مسبقاً)", FilesReceivedText, p.Existed)
                    : FilesReceivedText;
            }
        }
        else
        {
            item.Progress = L.T("استلام الملفات {0}%", p.Percent);
            return;
        }
        EndFileSendIfDone(p.Id);
    }

    /// <summary>
    /// The "received" tags stay on the PCs until every PC of that sending has the files (or failed), so the teacher
    /// sees which ones are still missing; then they go away a little later. Failures stay as notes.
    /// </summary>
    void EndFileSendIfDone(string offerId)
    {
        if (!_fileSends.TryGetValue(offerId, out var pcs) || pcs.Any(t => t.PendingFiles.ContainsKey(offerId))) return;
        _fileSends.Remove(offerId);
        int failed = pcs.Count(t => t.Note?.StartsWith(FilesFailedPrefix, StringComparison.Ordinal) == true);
        Activity = L.T("انتهى إرسال الملفات: استلمها {0} من {1} حاسوب", pcs.Count - failed, pcs.Count) + (failed > 0 ? L.T("، فشل {0}", failed) : "");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            foreach (var t in pcs)
                if (t.PendingFiles.Count == 0 && t.Progress is { } shown && shown.StartsWith("✓", StringComparison.Ordinal)) t.Progress = null;
        };
        timer.Start();
    }

    async Task OnStudentFileSendAsync(StudentItem item, StudentFileSendPayload req)
    {
        if (string.IsNullOrWhiteSpace(req.Id) || req.Files is null || req.Files.Count == 0)
        {
            await Send(item, MsgType.StudentFileAck, new StudentFileAckPayload
            {
                Id = req.Id ?? "", Accepted = false, Error = L.T("لم تُحدَّد أي ملفات"),
            });
            return;
        }
        if (!Settings.AllowStudentFiles)
        {
            await Send(item, MsgType.StudentFileAck, new StudentFileAckPayload
            {
                Id = req.Id, Accepted = false, Error = L.T("الأستاذ أوقف استقبال الملفات حالياً"),
            });
            return;
        }
        if (req.Files.Any(f => f.Size < 0))
        {
            await Send(item, MsgType.StudentFileAck, new StudentFileAckPayload
            {
                Id = req.Id, Accepted = false, Error = L.T("بيانات الملف غير صالحة"),
            });
            return;
        }
        long total = req.Files.Sum(f => f.Size);
        if (Settings.StudentFilesMaxMb > 0 && total > (long)Settings.StudentFilesMaxMb * 1024L * 1024L)
        {
            await Send(item, MsgType.StudentFileAck, new StudentFileAckPayload
            {
                Id = req.Id, Accepted = false,
                Error = L.T("حجم الملفات ({0:0.#} م.ب) يتجاوز الحد المسموح ({1} م.ب)", total / 1048576.0, Settings.StudentFilesMaxMb),
            });
            return;
        }

        var studentDir = Path.Combine(Settings.EffectiveStudentFilesFolder, TodayFolderName, SafeFolderName(item.DisplayName));
        item.Note = null;
        item.Progress = L.T("يرسل ملفات للأستاذ...");
        Activity = L.T("استقبال {0} ملف من {1}...", req.Files.Count, item.DisplayName);

        var token = _files.AcceptUpload(req.Id, studentDir, req.Files,
            pct => _ui.BeginInvoke(new Action(() =>
            {
                if (item.Progress?.StartsWith("✓", StringComparison.Ordinal) != true)
                    item.Progress = L.T("يرسل للأستاذ {0}%", pct);
            })),
            (ok, error, saved) => _ui.BeginInvoke(new Action(() =>
                OnStudentUploadDone(item, req.Id, studentDir, ok, error, saved))));

        await Send(item, MsgType.StudentFileAck, new StudentFileAckPayload
        {
            Id = req.Id, Accepted = true, Token = token, Port = Ports.Files,
        });
    }

    void OnStudentUploadDone(StudentItem item, string id, string studentDir, bool ok, string? error, List<string> saved)
    {
        _ = Send(item, MsgType.StudentFileDone, new StudentFileDonePayload
        {
            Id = id, Ok = ok, Error = error, SavedCount = saved.Count,
        });
        if (ok)
        {
            item.RecordSentFiles(saved);
            foreach (var s in Students) s.SetShowPendingFiles(true);
            Raise(nameof(AnyStudentSentFiles), nameof(SentFilesSummary));
            item.Progress = L.T("✓ أرسل {0} ملف", saved.Count);
            Activity = L.T("استُلم {0} ملف من {1} في {2}", saved.Count, item.DisplayName, studentDir);
            StudentFilesReceived?.Invoke(item, studentDir, saved);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (item.Progress is { } shown && shown.StartsWith("✓", StringComparison.Ordinal))
                    item.Progress = null;
            };
            timer.Start();
        }
        else
        {
            item.Progress = null;
            item.Note = L.T("فشل استلام ملفات: ") + (error ?? L.T("خطأ غير معروف"));
            Activity = L.T("فشل استلام ملفات من {0}", item.DisplayName);
        }
    }

    static string SafeFolderName(string name)
    {
        var n = (name ?? "").Replace(StudentItem.NameSeparator, " - ").Trim();
        foreach (var c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
        n = n.Trim(' ', '.');
        return n.Length == 0 ? "Student" : n;
    }

    // ---------------------------------------------------------------- student program upgrade

    /// <summary>"1.2.1" from the setup's version information, null if it has none.</summary>
    public static string? SetupVersion(string setupPath) => ShortVersion(FileVersionInfo.GetVersionInfo(setupPath).FileVersion);

    /// <summary>MyClassRoom-Student-Setup.exe from 1.3.28 on, TeacherHelper-Student-Setup.exe before.</summary>
    public static bool IsStudentSetup(string setupPath) =>
        FileVersionInfo.GetVersionInfo(setupPath).OriginalFilename?.Trim() is { } name
        && (string.Equals(name, "MyClassRoom-Student-Setup.exe", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "TeacherHelper-Student-Setup.exe", StringComparison.OrdinalIgnoreCase));

    static string? ShortVersion(string? v) => System.Version.TryParse(v?.Trim(), out var parsed)
        ? new System.Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build)).ToString(3)
        : null;

    /// <summary>
    /// Sends the setup like a file; each PC installs it silently, restarts its program and comes back with the new
    /// version. PCs already on that version are skipped.
    /// </summary>
    public async Task<int> UpgradeAsync(IReadOnlyList<StudentItem> targets, string setupPath)
    {
        var version = SetupVersion(setupPath);
        var upgrade = new UpgradePayload
        {
            Offer = _files.Offer(new[] { setupPath }, FileDestination.Desktop, overwrite: true), // the PC picks its own folder
            Sha256 = await Task.Run(() => Crypto.FileSha256(setupPath)),
            Version = version,
        };
        var wanted = targets.Where(t => version is null || ShortVersion(t.Version) != version).ToList();
        foreach (var t in wanted)
        {
            t.PendingUpgrade = upgrade;
            t.UpgradeStarted = t.UpgradeSent = false;
            t.Note = null;
            t.Progress = t.Online ? L.T("إرسال التحديث...") : L.T("التحديث في الانتظار (غير متصل)");
        }
        var sends = new List<Task<bool>>();
        foreach (var t in wanted.Where(t => t.Online))
        {
            if (OtherSeatUpgrading(t)) t.Progress = OtherSeatText;
            else sends.Add(SendUpgradeAsync(t, upgrade)); // marks it sent at once, before the next seat is looked at
        }
        await Task.WhenAll(sends);
        Activity = L.T("تحديث برنامج التلميذ{0} على {1} حاسوب", (version is null ? "" : L.T(" إلى ") + version), wanted.Count);
        return wanted.Count;
    }

    static string OtherSeatText => L.T("التحديث عبر مقعد آخر من نفس الحاسوب...");

    /// <summary>How the SYSTEM task starts the setup (the student PC fills in %ProgramData%).</summary>
    const string SetupArguments = @"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=""%ProgramData%\TeacherHelper\upgrade-setup.log""";

    /// <summary>
    /// A multiseat PC has one installation for all its seats: the setup runs from one seat only (two at once would
    /// close each other's programs). The other seats are done when they come back with the new version.
    /// </summary>
    bool OtherSeatUpgrading(StudentItem item) =>
        item.Mac is not null && Students.Any(o => o != item && o.Mac == item.Mac && o.PendingUpgrade is not null && o.UpgradeSent);

    Task<bool> SendUpgradeAsync(StudentItem item, UpgradePayload upgrade)
    {
        if (item.Session is null) return Task.FromResult(false);
        item.UpgradeSent = true;
        // A standard account with the teacher key installs it through its SYSTEM task, which wants this signature.
        AdminRequest? request = null;
        if (item.Admin == AdminMode.Key)
        {
            request = SignFor(item, AdminKind.Setup, SetupArguments, upgrade.Sha256);
            Settings.Save();
        }
        return Send(item, MsgType.Upgrade, new UpgradePayload
        {
            Offer = OfferFor(item.Session, upgrade.Offer),
            Sha256 = upgrade.Sha256,
            Version = upgrade.Version,
            Request = request,
        });
    }

    void OnUpgradeResult(StudentItem item, ResultPayload r)
    {
        if (item.PendingUpgrade is null) return;
        if (!r.Ok)
        {
            var upgrade = item.PendingUpgrade;
            EndUpgrade(item, null); // the PC's message becomes the note
            // Multiseat PC: this seat could not (a standard user, say); another seat of the same PC may.
            var next = Students.FirstOrDefault(o => o != item && o.Mac is not null && o.Mac == item.Mac && o.Online
                                                    && o.PendingUpgrade == upgrade && !o.UpgradeSent);
            if (next is not null && !OtherSeatUpgrading(next))
            {
                next.Progress = L.T("إرسال التحديث...");
                _ = SendUpgradeAsync(next, upgrade!);
            }
            return;
        }
        item.UpgradeStarted = true;
        item.Progress = L.T("تثبيت التحديث...");
    }

    /// <summary>On every hello: the new version means done; the old one after the setup started means it failed.</summary>
    void CheckUpgrade(StudentItem item)
    {
        if (item.PendingUpgrade is not { } upgrade) return;
        if (upgrade.Version is not null && ShortVersion(item.Version) == upgrade.Version)
        {
            if (item.UpgradeSent && item.Mac is not null && Students.Any(o => o != item && o.Mac == item.Mac))
                CheckSeatsLater(item);
            EndUpgrade(item, L.T("تم التحديث إلى ") + upgrade.Version);
        }
        else if (item.UpgradeStarted)
            EndUpgrade(item, upgrade.Version is null ? L.T("انتهى التحديث")
                : L.T(@"لم يكتمل التحديث (السجل على الحاسوب: C:\ProgramData\TeacherHelper\upgrade-setup.log)"));
    }

    // ---- multiseat PCs after an update: the setup closed the agent in every seat, but only the seat that ran it
    // gets it back at once (the others at their next sign-in). Those seats are marked and the teacher is offered a
    // restart of these PCs.

    // MultiSeat's "Stop" only disconnects a seat, so stopping and starting it again is not a new sign-in.
    static string SeatRestartNote =>
        L.T("تم تحديث البرنامج على هذا الحاسوب. يعود إلى هذا المقعد بعد إعادة تشغيل الحاسوب أو تسجيل الخروج ثم الدخول (إيقاف المقعد وتشغيله لا يكفي).");
    readonly HashSet<StudentItem> _updatedMultiseat = new();
    DispatcherTimer? _seatCheckTimer;

    /// <summary>Multiseat PCs whose other seats stayed without the program after an update (one seat each).</summary>
    public event Action<IReadOnlyList<StudentItem>>? MultiseatRestartSuggested;

    /// <summary>The other seats get some time to come back (they may have been restarted by hand).</summary>
    void CheckSeatsLater(StudentItem updated)
    {
        _updatedMultiseat.Add(updated);
        if (_seatCheckTimer is null)
        {
            _seatCheckTimer = new DispatcherTimer(DispatcherPriority.Normal, _ui) { Interval = TimeSpan.FromSeconds(15) };
            _seatCheckTimer.Tick += (_, _) => { _seatCheckTimer.Stop(); CheckSeatsNow(); };
        }
        _seatCheckTimer.Stop();
        _seatCheckTimer.Start();
    }

    void CheckSeatsNow()
    {
        var restart = new List<StudentItem>();
        foreach (var pc in _updatedMultiseat)
        {
            // Seats connected lately that did not come back (not those nobody was signed in to).
            var waiting = Students.Where(o => o != pc && o.Mac == pc.Mac && !o.Online
                                              && o.LastSeen is { } seen && DateTime.Now - seen < TimeSpan.FromMinutes(10)).ToList();
            foreach (var seat in waiting)
            {
                if (seat.PendingUpgrade is not null) EndUpgrade(seat, null);
                seat.Progress = null;
                seat.Note = SeatRestartNote;
            }
            if (waiting.Count > 0 && pc.Online) restart.Add(pc);
        }
        _updatedMultiseat.Clear();
        if (restart.Count == 0) return;
        Activity = L.T("حواسيب متعددة المقاعد تحتاج إعادة تشغيل بعد التحديث: ") + string.Join(L.T("، "), restart.Select(p => p.PcName));
        MultiseatRestartSuggested?.Invoke(restart);
    }

    static void EndUpgrade(StudentItem item, string? note)
    {
        item.PendingUpgrade = null;
        item.UpgradeStarted = item.UpgradeSent = false;
        item.Progress = null;
        if (note is not null) item.Note = note;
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
            KeyboardsFrArOnly = Settings.AddonKeyboards && Settings.KeyboardsFrArOnly,
            KeyboardsAddFrAr = Settings.AddonKeyboards && Settings.KeyboardsAddFrAr,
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

    // ---------------------------------------------------------------- watching one student

    /// <summary>Opens (or switches) the viewer on this PC, controlling it at once if asked. Returns an error message, or null.</summary>
    public async Task<string?> WatchAsync(StudentItem item, bool control = false)
    {
        if (!item.Online || item.Session is null) return L.T("هذا الحاسوب غير متصل.");
        if (ScreenCaster.FfmpegPath is null) return L.T("ffmpeg.exe غير موجود — أعد تثبيت برنامج الأستاذ.");

        if (_exhibit is not null && _exhibit != item) await StopShareAsync(); // the class sees the watched PC only
        if (_viewWindow?.Item is { } previous && previous != item && previous.Online)
            _ = Send(previous, MsgType.ViewStop);
        string token;
        try
        {
            token = _viewer.Start(item.ScreenWidth, item.ScreenHeight);
        }
        catch (Exception ex)
        {
            Log.Error("Viewer could not start", ex);
            return L.T("تعذر فتح منفذ المشاهدة: ") + ex.Message;
        }

        if (_viewWindow is null)
        {
            _viewWindow = new StudentViewWindow(this, item) { Owner = System.Windows.Application.Current?.MainWindow };
            _viewWindow.Closed += (_, _) =>
            {
                var watched = _viewWindow?.Item;
                _viewWindow = null;
                _viewer.Stop();
                if (_exhibit is not null) _ = StopShareAsync();
                if (watched is not null && watched.Online) _ = Send(watched, MsgType.ViewStop);
            };
        }
        _viewWindow.Watch(item, _viewer.Bitmap, control);
        LowerHand(item);

        // One PC at a time, so it may use more of the Wi-Fi than the class-wide share: sharp text, smooth control.
        // Shown to the class: the same stream goes to every PC, so the class-wide share settings.
        var preset = _exhibit == item ? Settings.StreamSettings : null;
        bool sent = await Send(item, MsgType.ViewStart, new ViewStartPayload
        {
            Host = item.Session.LocalIp.ToString(),
            Port = Ports.View,
            Token = token,
            Fps = preset?.Fps ?? 15,
            MaxHeight = preset?.Height ?? 1080,
            BitrateKbps = preset?.BitrateKbps ?? 2500,
            ShowNotice = Settings.ShowViewNotice,
            AllowControl = true,
        });
        if (!sent) return L.T("تعذر الاتصال بالحاسوب.");
        Activity = L.T("مشاهدة شاشة {0}", item.DisplayName);
        return null;
    }

    /// <summary>Diagnostics: "PC: frames shown, picture size".</summary>
    public string ViewerStatus => _viewWindow is null ? "not watching"
        : $"{_viewWindow.Item.PcName}: {_viewer.FramesShown} frames, {_viewer.Bitmap?.PixelWidth}x{_viewer.Bitmap?.PixelHeight}";

    public void StopWatching() => _viewWindow?.Close();

    public void SendPointer(StudentItem item, PointerPayload p) => _ = Send(item, MsgType.Pointer, p);

    public void SendInput(StudentItem item, InputPayload p) => _ = Send(item, MsgType.Input, p);

    /// <summary>Network test page: results arrive here (UI thread).</summary>
    public event Action<StudentItem, NetTestResultPayload>? NetTestResultReceived;

    public Task<bool> SendNetTest(StudentItem item, NetTestPayload p) => Send(item, MsgType.NetTest, p);

    /// <summary>The viewer is open on some PC (its stream competes with a network test).</summary>
    public bool IsWatching => _viewWindow is not null;

    /// <summary>After the settings changed: every PC online now (the others get them when they connect).</summary>
    public void ApplyRestrictions()
    {
        foreach (var s in Students.Where(s => s.Online))
            _ = SendRestrictionsAsync(s);
    }

    // ---------------------------------------------------------------- quiz

    public async Task StartQuizAsync(Quiz quiz, QuizSetup setup, IReadOnlyList<StudentItem> targets)
    {
        if (Quiz is not null) await StopQuizAsync();
        var session = new QuizSession(quiz, setup);
        session.Report.Pictures = Settings.QuizReportPictures;
        _quizSyncs.Clear();
        _askedMoves.Clear();
        foreach (var t in targets) session.AddRow(t);
        Quiz = session;
        Raise(nameof(Quiz));
        _quizSaveTimer.Start();
        SaveQuizAsync();
        var online = targets.Where(t => t.Online).ToList();
        await Task.WhenAll(online.Select(t => SendQuizStart(session, session.RowFor(t)!)));
        Activity = L.T("تم إرسال الاختبار إلى {0} حاسوب", online.Count) + (session.Waiting ? L.T(" (ينتظر كتابة الأسماء ثم البدء)") : "");
    }

    /// <summary>The teacher starts a quiz that waited for the names: the questions show and the clock starts everywhere.</summary>
    public async Task BeginQuizAsync()
    {
        if (Quiz is not { } quiz || !quiz.Waiting) return;
        quiz.Begin();
        SaveQuizAsync();
        _quizSyncs.Clear();
        var rows = quiz.Rows.Where(r => r.Pc.Online && !r.Submitted).ToList();
        Log.Info($"Quiz '{quiz.Quiz.Title}' started by the teacher: {quiz.Rows.Count(r => r.Name is not null)} of {quiz.Rows.Count} names typed");
        await Task.WhenAll(rows.Select(r => SendQuizBegin(quiz, r.Pc)));
        Activity = L.T("بدأ الاختبار عند {0} حاسوب", rows.Count);
    }

    Task<bool> SendQuizBegin(QuizSession quiz, StudentItem item) =>
        Send(item, MsgType.QuizBegin, new QuizTimePayload { QuizId = quiz.Id, SecondsLeft = quiz.SecondsLeft });

    /// <summary>
    /// The quiz to one PC. That PC's state sent before it got the quiz may still be on the way (slow Wi-Fi): it must
    /// not look like a missed quiz, sent once more, which would bring the student back to the name page.
    /// </summary>
    Task<bool> SendQuizStart(QuizSession quiz, QuizRow row, bool reset = false)
    {
        _quizSyncs[row.Pc] = new QuizSync { At = DateTime.Now + QuizStartGrace };
        return Send(row.Pc, MsgType.QuizStart, quiz.PayloadFor(row, reset));
    }

    static readonly TimeSpan QuizStartGrace = TimeSpan.FromSeconds(15);

    /// <summary>
    /// The row of a PC in that quiz. A seat of a multiseat PC taking the quiz that has none yet (its tile was split
    /// from the PC's during the quiz) gets one: the teacher sent the quiz to that PC. Its messages can arrive before
    /// the connection is set up (<see cref="ReapplyAsync"/>), and were lost: an empty name with the answers there.
    /// </summary>
    QuizRow? QuizRowFor(QuizSession quiz, StudentItem item)
    {
        if (quiz.RowFor(item) is { } row) return row;
        if (quiz != Quiz || item.Mac is null || !quiz.Rows.Any(r => r.Pc.Mac == item.Mac)) return null;
        Log.Info($"{item.PcLabel}: new seat of a PC taking the quiz; quiz sent to it too");
        row = quiz.AddRow(item);
        quiz.Report.Changed(row);
        _quizDirty = true;
        return row;
    }

    /// <summary>The name the PC shows in its state: a name message lost on the way still reaches the results.</summary>
    void TakeReportedName(QuizSession quiz, QuizRow row, StudentState state)
    {
        if (row.Name is not null || state.QuizId != quiz.Id || string.IsNullOrWhiteSpace(state.QuizName)) return;
        if (DateTime.Now - row.ResetAt < QuizStartGrace) return; // the old name, from before "start over"
        row.Name = state.QuizName!.Trim();
        quiz.Report.Changed(row);
        if (quiz == Quiz) _quizDirty = true;
        Log.Info($"{row.Pc.PcLabel}: quiz name taken from the PC's state (the name message did not arrive)");
        OnQuizName(quiz, row);
    }

    /// <summary>Pairs (left PC, new PC) already asked about: the teacher is asked once.</summary>
    readonly HashSet<Tuple<QuizRow, QuizRow>> _askedMoves = new();

    /// <summary>
    /// A name came in. The same name on another PC that has not handed in: most likely that PC stopped working and the
    /// student sat at an empty one. The teacher confirms (a student may also have picked a classmate's name by mistake),
    /// then the answers go to the new PC, the student goes on there with the time left, and the old PC leaves the quiz.
    /// Otherwise both rows show "اسم مكرر".
    /// </summary>
    void OnQuizName(QuizSession quiz, QuizRow row)
    {
        quiz.MarkDuplicates();
        if (!row.Duplicate || quiz != Quiz) return;
        if (quiz.MovedFrom(row) is not { } from)
        {
            Activity = L.T("تنبيه: الاسم «{0}» مكرر في الاختبار ({1})", row.Name, row.Pc.PcLabel);
            return;
        }
        if (!_askedMoves.Add(Tuple.Create(from, row))) return;
        Log.Info($"{row.Pc.PcLabel}: quiz name already on {from.Pc.PcLabel} ({from.Answers.Count} answers, {(from.Pc.Online ? "online" : "offline")}): asking the teacher");
        _ui.BeginInvoke(new Action(async () =>
        {
            var state = from.Pc.Online ? L.T("متصل") : L.T("غير متصل");
            bool move = Dialogs.Confirm(
                L.T("«{0}» اختار اسمه على {1}، وهذا الاسم موجود أيضاً على {2} ({3}، أجاب عن {4} سؤال).\n\n", row.Name, row.Pc.PcLabel, from.Pc.PcLabel, state, from.Answers.Count) +
                L.T("هل انتقل التلميذ من {0} إلى {1} (توقف الحاسوب)؟\n\n", from.Pc.PcLabel, row.Pc.PcLabel) +
                L.T("نعم: تنتقل إجاباته إلى {0} ويكمل الاختبار هناك بالوقت المتبقي، ويُغلق الاختبار على {1}.\n", row.Pc.PcLabel, from.Pc.PcLabel) +
                L.T("لا: يبقى الحاسوبان في النتائج، مع تنبيه «اسم مكرر» (يمكنك «من البداية» لتصحيح الاسم)."));
            // Things may have changed while the question was shown.
            if (!move || Quiz != quiz || !quiz.Rows.Contains(from) || !quiz.Rows.Contains(row) || from.Submitted || row.Submitted
                || from.Name is null || row.Name is null || !QuizNames.Same(from.Name, row.Name)) return;
            quiz.Move(from, row);
            quiz.Report.Changed(row);
            SaveQuizAsync();
            _quizSyncs.Remove(from.Pc);
            Log.Info($"Quiz moved from {from.Pc.PcLabel} to {row.Pc.PcLabel} ({row.Answers.Count} answers) by the teacher");
            Activity = L.T("انتقل «{0}» من {1} إلى {2} مع إجاباته", row.Name, from.Pc.PcLabel, row.Pc.PcLabel);
            if (from.Pc.Online) await Send(from.Pc, MsgType.QuizStop, new QuizSubmitPayload { QuizId = quiz.Id });
            await SendQuizStart(quiz, row);
        }));
    }

    /// <summary>Sends the quiz again to one PC: keeps the answers (the name can be corrected), or starts over.</summary>
    public Task<bool> ResendQuizAsync(QuizRow row, bool reset)
    {
        if (Quiz is null) return Task.FromResult(false);
        if (reset) Quiz.Reset(row);
        else
        {
            row.Submitted = false;
            row.TimedOut = false;
        }
        Quiz.Report.Changed(row);
        SaveQuizAsync();
        return SendQuizStart(Quiz, row, reset);
    }

    /// <summary>
    /// Takes PCs that are not connected out of the quiz (absent, broken, not in this lesson): they leave the results
    /// and the report, and if one comes back its quiz closes.
    /// </summary>
    public int RemoveOfflineFromQuiz(IEnumerable<QuizRow> rows)
    {
        if (Quiz is not { } quiz) return 0;
        int removed = 0;
        foreach (var row in rows.Where(r => !r.Pc.Online).ToList())
        {
            quiz.RemoveRow(row);
            Log.Info($"{row.Pc.PcLabel}: taken out of the quiz (not connected)");
            removed++;
        }
        if (removed > 0)
        {
            SaveQuizAsync();
            Activity = L.T("تم حذف {0} حاسوب غير متصل من الاختبار", removed);
        }
        return removed;
    }

    /// <summary>Text size on the student PCs, changed during the quiz (also for those that join later).</summary>
    public async Task SetQuizFontAsync(int percent)
    {
        if (Quiz is not { } quiz) return;
        quiz.Setup.FontPercent = percent;
        Settings.LastQuizSetup.FontPercent = percent;
        Settings.Save();
        SaveQuizAsync();
        var font = new QuizFontPayload { QuizId = quiz.Id, FontPercent = percent };
        await Task.WhenAll(quiz.Rows.Where(r => r.Pc.Online && !r.Submitted).Select(r => Send(r.Pc, MsgType.QuizFont, font)));
        Activity = L.T("حجم الخط عند التلاميذ: {0}%", percent);
    }

    /// <summary>
    /// More time for the whole class. PCs that were stopped by the end of the time get the quiz back, with their
    /// answers; PCs that are off get the new time when they reconnect.
    /// </summary>
    public async Task AddQuizTimeAsync(int minutes)
    {
        if (Quiz is not { } quiz || quiz.Waiting) return; // the clock has not started yet
        quiz.AddTime(minutes);
        SaveQuizAsync();
        _quizSyncs.Clear();
        var time = new QuizTimePayload { QuizId = quiz.Id, SecondsLeft = quiz.SecondsLeft };
        var sends = new List<Task<bool>>();
        foreach (var row in quiz.Rows.Where(r => r.Pc.Online))
        {
            if (row.Submitted && row.TimedOut)
            {
                row.Submitted = false;
                row.TimedOut = false;
                sends.Add(SendQuizStart(quiz, row));
            }
            else if (!row.Submitted) sends.Add(Send(row.Pc, MsgType.QuizTime, time));
        }
        await Task.WhenAll(sends);
        Activity = L.T("تمت إضافة {0} دقيقة للاختبار", minutes);
    }

    // Quiz messages from the teacher (start, time) are not confirmed one by one: instead each PC reports the quiz it
    // shows and its time left (StudentState), and what differs from the teacher's quiz is sent again until it matches.
    sealed class QuizSync { public DateTime At; public int Tries; }
    readonly Dictionary<StudentItem, QuizSync> _quizSyncs = new();
    const int QuizSyncMaxTries = 6;
    static readonly TimeSpan QuizSyncEvery = TimeSpan.FromSeconds(5);
    const double QuizClockToleranceSeconds = 8;

    void CheckQuizSync()
    {
        if (Quiz is not { } quiz)
        {
            _quizSyncs.Clear();
            return;
        }
        foreach (var row in quiz.Rows.ToList())
            CheckQuizSync(quiz, row);
    }

    void CheckQuizSync(QuizSession quiz, QuizRow row)
    {
        var item = row.Pc;
        if (!item.Online || row.Submitted || item.Reported is not { } rep) return;

        bool start = false, time = false, begin = false;
        if (rep.QuizId != quiz.Id) start = true;
        else if (!quiz.Waiting && rep.QuizWaiting) begin = true;
        else if (quiz.SecondsLeft is { } expected && rep.QuizSecondsLeft is { } reported)
        {
            if (rep.QuizTimedOut && expected > 5) start = true; // stopped by a time that was then extended: the window is closed to time
            else if (expected > 0)
            {
                double actual = reported < 0 ? double.PositiveInfinity : reported - (DateTime.UtcNow - item.ReportedAt).TotalSeconds;
                time = Math.Abs(actual - expected) > QuizClockToleranceSeconds;
            }
        }
        if (!start && !time && !begin)
        {
            _quizSyncs.Remove(item);
            return;
        }

        if (!_quizSyncs.TryGetValue(item, out var last)) _quizSyncs[item] = last = new QuizSync();
        if (last.Tries >= QuizSyncMaxTries || DateTime.Now - last.At < QuizSyncEvery) return;
        last.At = DateTime.Now;
        last.Tries++;
        Log.Info($"{item.PcLabel}: quiz {(start ? "missing or out of date" : begin ? "still waiting for the start" : "clock differs")} there, sent again (try {last.Tries})");
        _ = start ? Send(item, MsgType.QuizStart, quiz.PayloadFor(row))
            : begin ? SendQuizBegin(quiz, item)
            : Send(item, MsgType.QuizTime, new QuizTimePayload { QuizId = quiz.Id, SecondsLeft = quiz.SecondsLeft });
    }

    /// <summary>
    /// Quizzes ended in the last 2 hours: a PC that was off the Wi-Fi at the end still hands in what the student did
    /// meanwhile (added to the results and the saved report).
    /// </summary>
    readonly List<QuizSession> _endedQuizzes = new();
    static readonly TimeSpan LateQuizAnswers = TimeSpan.FromHours(2);

    QuizSession? QuizFor(string quizId, StudentItem item, string what)
    {
        if (Quiz is { } q && q.Id == quizId) return q;
        var ended = _endedQuizzes.FirstOrDefault(e => e.Id == quizId && DateTime.Now - e.EndedAt < LateQuizAnswers);
        if (ended is not null) Log.Info($"{item.PcLabel}: late quiz {what} added to '{ended.Quiz.Title}'");
        return ended;
    }

    /// <summary>The PC stops sending it again (agents from 1.3.18 number their quiz messages; 0 = older agent).</summary>
    static void AckQuiz(StudentItem item, string quizId, long seq)
    {
        if (seq > 0) _ = Send(item, MsgType.QuizAck, new QuizAckPayload { QuizId = quizId, Seq = seq });
    }

    // ---------------------------------------------------------------- to-do list

    /// <summary>The list on the students' screens (null: none).</summary>
    public TodoSession? Todo { get => _todo; private set => Set(ref _todo, value); }
    TodoSession? _todo;

    /// <summary>A tick arrived or the list changed: what the to-do window shows is out of date.</summary>
    public event Action? TodoChanged;

    bool _todoDirty;

    /// <summary>A new list for <paramref name="targets"/> (the one shown before closes there).</summary>
    public async Task StartTodoAsync(string title, IReadOnlyList<string> lines, IReadOnlyList<StudentItem> targets)
    {
        if (Todo is not null) await StopTodoAsync();
        var todo = new TodoSession(Crypto.NewNonce(), title, TodoSession.Match(new List<TodoTask>(), lines), DateTime.Now);
        foreach (var t in targets) todo.Targets.Add(t);
        Todo = todo;
        SaveTodo();
        RefreshTodo();
        var sent = await Task.WhenAll(targets.Where(t => t.Online).Select(t => Send(t, MsgType.TodoStart, todo.PayloadFor(t))));
        int offline = targets.Count(t => !t.Online);
        Activity = L.T("أُرسلت قائمة المهام إلى {0} حاسوب", sent.Count(ok => ok)) + (offline > 0 ? L.T(" (و{0} غير متصل تصله عند الاتصال)", offline) : "");
        Log.Info($"To-do list '{title}' sent ({lines.Count} tasks) to {sent.Count(ok => ok)} PC(s), {offline} offline");
    }

    /// <summary>
    /// The teacher edited the list shown: same id, so each PC keeps the ticks of the tasks kept;
    /// <paramref name="add"/>: PCs that get it now too.
    /// </summary>
    public async Task UpdateTodoAsync(string title, IReadOnlyList<string> lines, IEnumerable<StudentItem> add)
    {
        if (Todo is not { } todo) return;
        todo.Title = title;
        todo.Tasks = TodoSession.Match(todo.Tasks, lines);
        var ids = new HashSet<string>(todo.Tasks.Select(t => t.Id));
        foreach (var done in todo.Done.Values) done.IntersectWith(ids);
        foreach (var t in add)
            if (todo.Targets.Add(t)) todo.LastProgress[t] = DateTime.Now;
        SaveTodo();
        RefreshTodo();
        var online = todo.Targets.Where(t => t.Online).ToList();
        await Task.WhenAll(online.Select(t => Send(t, MsgType.TodoStart, todo.PayloadFor(t))));
        Activity = L.T("تم تحديث قائمة المهام على {0} حاسوب", online.Count);
        Log.Info($"To-do list '{title}' updated ({lines.Count} tasks)");
    }

    /// <summary>Closes the list on every PC (the ones offline close it when they reconnect).</summary>
    public async Task StopTodoAsync()
    {
        if (Todo is not { } todo) return;
        Todo = null;
        SaveTodo();
        foreach (var t in todo.Targets) t.SetTodo(0, 0, false, null, null);
        TodoChanged?.Invoke();
        await Task.WhenAll(todo.Targets.Where(t => t.Online).Select(t => Send(t, MsgType.TodoStop, new TodoStopPayload { Id = todo.Id })));
        Activity = L.T("تم إنهاء قائمة المهام");
    }

    void OnTodoProgress(StudentItem item, TodoProgressPayload p)
    {
        if (Todo is not { } todo || p.Id != todo.Id || !todo.Targets.Contains(item)) return;
        var ids = new HashSet<string>(todo.Tasks.Select(t => t.Id));
        int before = todo.DoneCount(item);
        todo.Done[item] = new HashSet<string>((p.Done ?? new List<string>()).Where(ids.Contains));
        if (todo.DoneCount(item) > before) todo.LastProgress[item] = DateTime.Now;
        _todoDirty = true;
        RefreshTodo();
    }

    /// <summary>
    /// Progress on each tile. A PC stands out when it is not finished and either ticked nothing new for
    /// <see cref="TeacherSettings.TodoStallMinutes"/>, or is 2 tasks or more behind most of the class (the median).
    /// </summary>
    public void RefreshTodo()
    {
        if (Todo is not { } todo)
        {
            TodoChanged?.Invoke();
            return;
        }
        if (_todoDirty) SaveTodo();
        int total = todo.Tasks.Count;
        var counts = todo.Targets.Where(t => t.Online).Select(todo.DoneCount).OrderBy(n => n).ToList();
        int median = counts.Count == 0 ? 0 : counts[counts.Count / 2];
        var stall = TimeSpan.FromMinutes(Math.Max(1, Settings.TodoStallMinutes));
        foreach (var t in todo.Targets)
        {
            int done = todo.DoneCount(t);
            bool moved = todo.LastProgress.TryGetValue(t, out var at);
            var idle = DateTime.Now - (moved ? at : todo.StartedAt);
            bool stalled = idle >= stall, late = median - done >= 2;
            bool behind = t.Online && total > 0 && done < total && (stalled || late);
            string? hint = !behind ? null : string.Join("\n", new[]
            {
                stalled ? (moved ? L.T("لم يتقدّم منذ ") : L.T("لم يُنجز أي مهمة منذ ")) + (int)idle.TotalMinutes + L.T(" دقيقة") : null,
                late ? L.T("متأخر عن القسم: أنجز {0} وأغلب التلاميذ {1}", done, median) : null,
            }.Where(x => x is not null));
            t.SetTodo(done, total, behind, hint, moved ? at.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) : null);
        }
        if (Settings.SortBy == StudentSort.Todo) Resort();
        TodoChanged?.Invoke();
    }

    void SaveTodo()
    {
        _todoDirty = false;
        Settings.ActiveTodo = Todo is not { } todo ? null : new ActiveTodo
        {
            Id = todo.Id, Title = todo.Title, Tasks = todo.Tasks, StartedAt = todo.StartedAt,
            Targets = todo.Targets.Select(t => t.SeatKey).ToList(),
            Done = todo.Done.ToDictionary(d => d.Key.SeatKey, d => d.Value.ToList()),
        };
        Settings.Save();
    }

    /// <summary>The teacher program restarted while a list was out: it carries on (the PCs still show it).</summary>
    void LoadTodo()
    {
        if (Settings.ActiveTodo is not { } saved || string.IsNullOrEmpty(saved.Id)) return;
        // An old lesson's list is not given back.
        if (DateTime.Now - saved.StartedAt > TimeSpan.FromHours(12))
        {
            Settings.ActiveTodo = null;
            return;
        }
        var todo = new TodoSession(saved.Id, saved.Title, saved.Tasks ?? new List<TodoTask>(), saved.StartedAt);
        foreach (var key in saved.Targets ?? new List<string>())
        {
            if (Students.FirstOrDefault(s => s.SeatKey == key) is not { } item) continue;
            todo.Targets.Add(item);
            if (saved.Done is not null && saved.Done.TryGetValue(key, out var done)) todo.Done[item] = new HashSet<string>(done);
            todo.LastProgress[item] = DateTime.Now; // the teacher's restart is not the student's delay
        }
        _todo = todo;
        RefreshTodo();
    }

    /// <summary>
    /// Each student's correction on their screen, as data (<see cref="QuizReviews"/>): nothing to draw here, and a few
    /// KB per PC for a quiz without pictures. Returns how many PCs received it.
    /// </summary>
    public async Task<int> SendCorrectionAsync(QuizSession quiz, IReadOnlyList<QuizRow> rows)
    {
        int sent = 0;
        foreach (var row in rows)
        {
            if (!row.Pc.Online) continue;
            try
            {
                var payload = QuizReviews.For(quiz, row);
                payload.CloseAfterMinutes = CorrectionMinutes;
                if (await Send(row.Pc, MsgType.QuizReview, payload)) sent++;
                Log.Info($"{row.Pc.PcLabel}: quiz correction sent ({payload.Questions.Count} questions, {payload.Images.Count} pictures, " +
                         $"{payload.Images.Values.Sum(p => p.Length) / 1024} KB of pictures)");
            }
            catch (Exception ex)
            {
                Log.Error($"{row.Pc.PcLabel}: quiz correction not sent", ex);
            }
        }
        Activity = L.T("تم إرسال التصحيح إلى {0} تلميذ", sent);
        return sent;
    }

    // ---------------------------------------------------------------- handing out the quiz reports (later lesson)

    /// <summary>The reports being handed out now (null: none). Started for one group, ended before the next.</summary>
    public ResultsRun? Results { get; private set; }

    /// <summary>A student took a report, or asked for a name that has none (UI thread).</summary>
    public event Action? ResultsChanged;

    public static bool CanTakeResults(StudentItem item) =>
        Version.TryParse(item.Version ?? "", out var v) && v >= ResultsStartPayload.Since;

    static string DownloadingResult => L.T("تحميل النتيجة");

    public static string NoResultsSupport => L.T("لا يدعم توزيع النتائج: حدّث برنامج التلميذ");

    /// <summary>Shows the "pick your class and name" page on the PCs; returns on how many it opened.</summary>
    public async Task<int> StartResultsAsync(ResultsQuiz quiz, IReadOnlyList<StudentItem> targets)
    {
        if (Results is not null) await StopResultsAsync();
        var run = new ResultsRun(quiz, targets);
        Results = run;
        var online = targets.Where(t => t.Online).ToList();
        foreach (var t in online.Where(t => !CanTakeResults(t))) t.Note = NoResultsSupport;
        var ready = online.Where(CanTakeResults).ToList();
        foreach (var t in ready)
        {
            t.Note = null;
            t.Progress = ResultsRun.WaitingText;
        }
        var sent = await Task.WhenAll(ready.Select(t => Send(t, MsgType.ResultsStart, run.Payload)));
        int count = sent.Count(ok => ok);
        Activity = L.T("توزيع نتائج «{0}» على {1} حاسوب", quiz.Title, count);
        Log.Info($"Results of '{quiz.Title}' handed out: {quiz.Entries.Count} reports, page shown on {count} PCs");
        ResultsChanged?.Invoke();
        return count;
    }

    public async Task StopResultsAsync()
    {
        var run = Results;
        if (run is null) return;
        Results = null;
        foreach (var t in run.Targets)
        {
            if (t.Progress is { } p && (p == ResultsRun.WaitingText || p.StartsWith(ResultsRun.ReceivedPrefix, StringComparison.Ordinal) || p.StartsWith(DownloadingResult, StringComparison.Ordinal))) t.Progress = null;
            if (t.Note == NoResultsSupport || t.Note?.StartsWith(ResultsRun.MissingPrefix, StringComparison.Ordinal) == true) t.Note = null;
        }
        await Task.WhenAll(run.Targets.Where(t => t.Online && CanTakeResults(t))
            .Select(t => Send(t, MsgType.ResultsStop, new ResultsStopPayload { Id = run.Id })));
        Activity = L.T("انتهى توزيع النتائج: استلم {0} تلميذ", run.Received.Count);
        Log.Info($"Results hand-out ended: {run.Received.Count} reports taken");
        ResultsChanged?.Invoke();
    }

    async Task OnResultsRequestAsync(StudentItem item, ResultsRequestPayload request)
    {
        var reply = new ResultsFilePayload { Id = request.Id, ClassName = request.ClassName, Name = request.Name };
        var run = Results;
        var entry = run is not null && run.Id == request.Id ? run.Quiz.Find(request.ClassName, request.Name) : null;
        if (run is null || run.Id != request.Id)
            reply.Error = L.T("انتهى توزيع النتائج.");
        else if (entry is null || item.Session is null)
        {
            reply.Error = L.T("لا يوجد تقرير بهذا الاسم. راجع الأستاذ.");
            item.Note = ResultsRun.MissingPrefix + request.Name;
            run.Missing.Add(new ResultsRun.Taken(item, request.ClassName, request.Name));
        }
        else
        {
            try
            {
                var hash = await Task.Run(() => Crypto.FileSha256(entry.Pdf));
                var offer = _files.Offer(new[] { entry.Pdf }, FileDestination.Desktop, overwrite: true, new[] { hash });
                offer.Files[0].Name = QuizStore.SafeName($"{run.Quiz.Title} - {entry.Name}", "report") + ".pdf";
                reply.Offer = OfferFor(item.Session, offer);
                run.Offers[offer.Id] = new ResultsRun.Taken(item, entry.ClassName, entry.Name);
                item.Progress = DownloadingResult + "...";
            }
            catch (Exception ex)
            {
                Log.Error($"Could not offer {entry.Pdf}", ex);
                reply.Error = L.T("تعذّرت قراءة التقرير عند الأستاذ. راجع الأستاذ.");
                item.Note = ResultsRun.MissingPrefix + request.Name;
            }
        }
        await Send(item, MsgType.ResultsFile, reply);
        ResultsChanged?.Invoke();
    }

    /// <summary>The download of a report: progress, then received (or failed).</summary>
    bool OnResultsProgress(StudentItem item, FileProgressPayload p)
    {
        if (Results is not { } run || !run.Offers.TryGetValue(p.Id, out var taken)) return false;
        if (p.Error is not null)
        {
            run.Offers.Remove(p.Id);
            item.Progress = null;
            item.Note = L.T("لم تصل نتيجة {0}: {1}", taken.Name, p.Error);
            Log.Info($"{item.PcLabel}: report of {taken.Name} not received: {p.Error}");
        }
        else if (p.Done)
        {
            run.Offers.Remove(p.Id);
            run.Received.Add(new ResultsRun.Taken(item, taken.ClassName, taken.Name));
            var here = run.Received.Where(t => t.Pc == item).Select(t => t.Name).Distinct();
            item.Progress = ResultsRun.ReceivedPrefix + string.Join(L.T("، "), here);
            if (item.Note?.StartsWith(ResultsRun.MissingPrefix, StringComparison.Ordinal) == true) item.Note = null;
            Log.Info($"{item.PcLabel}: report of {taken.Name} ({taken.ClassName}) received");
        }
        else
        {
            item.Progress = DownloadingResult + $" {p.Percent}%";
            return true;
        }
        ResultsChanged?.Invoke();
        return true;
    }

    /// <summary>Minutes a correction stays open on the students' screens unless closed before.</summary>
    public const int CorrectionMinutes = 10;

    /// <summary>The correction closed on every PC of the quiz (before the next group comes in).</summary>
    public async Task<int> CloseCorrectionAsync(QuizSession quiz)
    {
        var online = quiz.Rows.Where(r => r.Pc.Online).ToList();
        var results = await Task.WhenAll(online.Select(r => Send(r.Pc, MsgType.QuizReviewClose, new QuizSubmitPayload { QuizId = quiz.Id })));
        int closed = results.Count(ok => ok);
        Activity = L.T("أُغلق التصحيح على {0} حاسوب", closed);
        return closed;
    }

    /// <param name="discard">
    /// true: the report goes to the recycle bin; null: only when the quiz ended early (<see cref="QuizSession.EndedEarly"/>)
    /// and nobody handed in, i.e. started by mistake. Returns whether it went.
    /// </param>
    public async Task<bool> StopQuizAsync(bool? discard = null)
    {
        var session = Quiz;
        if (session is null) return false;
        bool drop = discard ?? (session.EndedEarly && !session.AnyHandedIn);
        _quizSaveTimer.Stop();
        _quizDirty = false;
        _quizStore.Clear();
        Quiz = null;
        Raise(nameof(Quiz));
        session.EndedAt = DateTime.Now;
        _endedQuizzes.RemoveAll(e => DateTime.Now - e.EndedAt > LateQuizAnswers);
        _endedQuizzes.Add(session);
        // The students' screens close first; the report (drawing 20+ pictures) is saved in the background after.
        await Task.WhenAll(session.Rows.Where(r => r.Pc.Online)
            .Select(r => Send(r.Pc, MsgType.QuizStop, new QuizSubmitPayload { QuizId = session.Id })));
        if (drop)
        {
            // Still in _endedQuizzes: a PC off the Wi-Fi gets its quiz closed when it is back; its late answers are dropped.
            await session.Report.DiscardAsync();
            Activity = L.T("حُذفت جلسة الاختبار القصيرة (في سلة المهملات)");
            Log.Info($"Quiz '{session.Quiz.Title}' ended early, " + (discard is null ? "nobody handed in" : "the teacher said it was started by mistake") + ": report discarded");
            return true;
        }
        Activity = L.T("انتهى الاختبار");
        _ = session.Report.SaveNow();
        return false;
    }

    /// <summary>Takes a snapshot on the UI thread and writes it to the older backup slot on a background thread.</summary>
    void SaveQuizAsync()
    {
        if (Quiz is not { } quiz) return;
        _quizDirty = false;
        var snapshot = QuizSessionStore.Snapshot(quiz);
        var gen = _quizStore.Generation;
        _ = Task.Run(() => _quizStore.Save(snapshot, gen));
    }

    /// <summary>Flushes the active exam snapshot synchronously (called when exiting without ending the exam).</summary>
    public void SaveQuizNow()
    {
        if (Quiz is not { } quiz) return;
        _quizDirty = false;
        var snapshot = QuizSessionStore.Snapshot(quiz);
        _quizStore.Save(snapshot, _quizStore.Generation);
    }

    /// <summary>
    /// Resumes an active exam after a power loss or unexpected restart from the newest valid snapshot (falling back
    /// to the older slot if the newer file was corrupted mid-write).
    /// </summary>
    void LoadQuiz()
    {
        if (_quizStore.Load(out bool fellBack) is not { } saved) return;
        saved.Setup.Roster = saved.Roster ?? new List<string>();
        var startedAt = new DateTime(saved.StartedAtUtcTicks, DateTimeKind.Utc).ToLocalTime();
        DateTime? endsAt = saved.EndsAtUtcTicks is { } t ? new DateTime(t, DateTimeKind.Utc) : null;
        var session = new QuizSession(saved.Quiz, saved.Setup, saved.Id, startedAt, saved.Waiting, endsAt);
        session.Report.Pictures = Settings.QuizReportPictures;

        foreach (var sr in saved.Rows)
        {
            var item = Students.FirstOrDefault(s => s.SeatKey == sr.SeatKey)
                ?? (sr.Mac is not null
                    ? Students.FirstOrDefault(s => s.Mac == sr.Mac && string.Equals(s.Seat, sr.Seat, StringComparison.OrdinalIgnoreCase))
                    : Students.FirstOrDefault(s => s.PcName.Equals(sr.PcName, StringComparison.OrdinalIgnoreCase) && string.Equals(s.Seat, sr.Seat, StringComparison.OrdinalIgnoreCase)));
            if (item is null)
            {
                item = new StudentItem(sr.PcName, sr.Mac) { Seat = sr.Seat };
                Insert(item);
            }
            var row = session.AddRow(item);
            row.Name = sr.Name;
            if (sr.Answers is not null)
            {
                foreach (var a in sr.Answers)
                    session.Answer(row, a.Key, a.Value);
            }
            row.TimedOut = sr.TimedOut;
            row.SubmittedAt = sr.SubmittedAtUtcTicks is { } st ? new DateTime(st, DateTimeKind.Utc).ToLocalTime() : null;
            row.Submitted = sr.Submitted;
            row.Refresh();
        }

        session.MarkDuplicates();
        Quiz = session;
        _quizSaveTimer.Start();
        Activity = fellBack
            ? L.T("تم استعادة الاختبار «{0}» من النسخة الاحتياطية", session.Quiz.Title)
            : L.T("تم استعادة الاختبار «{0}»", session.Quiz.Title);
        Log.Info($"Resumed active quiz '{session.Quiz.Title}' ({session.Rows.Count} PCs, {session.Rows.Sum(r => r.Answers.Count)} answers)" +
                 (fellBack ? " from backup slot" : ""));
    }
}

/// <summary>A new user on a multiseat PC, put on a guessed seat (<see cref="Provisional"/>) until the teacher answers.</summary>
sealed class SeatQuestion
{
    public SeatQuestion(StudentSession session, StudentItem provisional, string user, string? previousUser,
                        DateTime? previousSeen, IReadOnlyList<StudentItem> candidates)
    {
        Session = session;
        Provisional = provisional;
        User = user;
        PreviousUser = previousUser;
        PreviousSeen = previousSeen;
        Candidates = candidates;
    }

    public StudentSession Session { get; }
    public StudentItem Provisional { get; }
    public string User { get; }

    /// <summary>The guessed tile's user and last-seen time before, given back when the teacher picks another seat.</summary>
    public string? PreviousUser { get; }
    public DateTime? PreviousSeen { get; }

    /// <summary>The offline seats of that PC this user may be on (the guess first).</summary>
    public IReadOnlyList<StudentItem> Candidates { get; }
}
