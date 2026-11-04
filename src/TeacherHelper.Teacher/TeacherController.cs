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
    readonly ScreenCaster _caster = new();
    readonly CursorCaster _cursor = new();
    /// <summary>Per viewing PC: pointer shapes it already has, last position sent.</summary>
    readonly Dictionary<StudentItem, CursorPeer> _cursorPeers = new();
    int _cursorQueued;
    /// <summary>The running share sends the mouse pointer apart from the video.</summary>
    bool _separateCursor;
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
        };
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
        UpdateCurrentClass();
        _statusTimer.Tick += (_, _) =>
        {
            ExpireWrongPasswords();
            UpdateCurrentClass();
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

    /// <summary>Progress / result of the last action, shown in the status bar.</summary>
    public string Activity { get => _activity; set => Set(ref _activity, value); }

    public int OnlineCount => Students.Count(s => s.Online);
    public string CountText => $"المتصلون: {OnlineCount} / {Students.Count}";

    /// <summary>Students waiting for help (status bar).</summary>
    public int HelpCount => Students.Count(s => s.Online && s.HelpRaised);
    public string HelpText => HelpCount == 0 ? "" : $"طلبات المساعدة: {HelpCount}";

    /// <summary>PCs turned away lately because their class password differs from ours.</summary>
    public int WrongPasswordCount => Students.Count(s => s.State == StudentStateKind.WrongPassword);

    public string WrongPasswordText =>
        WrongPasswordCount == 0 ? ""
        : (WrongPasswordCount == 1 ? "حاسوب واحد" : $"{WrongPasswordCount} حواسيب") + " بكلمة سر قسم مختلفة"
          + (OnlineCount == 0 && WrongPasswordCount >= 2 ? " — ربما كلمة سرك هي المختلفة (الإعدادات)" : "");

    public string WrongPasswordHint => WrongPasswordCount == 0 ? "" : WrongPasswordNote
        + "\n\nإذا كانت كل الحواسيب كذلك فالأرجح أن كلمة سر الأستاذ هي المختلفة: غيّرها من الإعدادات ← كلمة سر القسم ثم أعد تشغيل البرنامج.";

    const string WrongPasswordNote =
        "كلمة سر القسم على هذا الحاسوب تختلف عن كلمة سرك (ليست مشكلة جدار حماية). "
        + "على حاسوب التلميذ: انقر بالزر الأيمن على أيقونة مساعد الأستاذ قرب الساعة ← «إدخال كلمة سر القسم الصحيحة» واكتب كلمة سرك، "
        + "أو أعد تثبيت برنامج التلميذ بكلمة السر الصحيحة.";

    /// <summary>The student retries every 30 s while turned away; without a new try for this long the tile is just offline.</summary>
    static readonly TimeSpan WrongPasswordExpiry = TimeSpan.FromSeconds(95);

    /// <summary>Networks reported by the students after "Scan" (item, its list).</summary>
    public event Action<StudentItem, List<WifiNetwork>>? WifiNetworksReceived;

    public string TeacherIps
    {
        get
        {
            var ips = NetUtil.LocalAddresses().Select(u => u.Address.ToString()).Distinct().ToList();
            return ips.Count == 0 ? "لا توجد شبكة" : "عنوان الأستاذ: " + string.Join("، ", ips);
        }
    }

    public bool CasterOk => ScreenCaster.FfmpegPath is not null;

    public string CasterText =>
        ScreenCaster.FfmpegPath is null ? "ffmpeg.exe غير موجود — أعد التثبيت"
        : _detecting ? "فحص كرت الشاشة..."
        : "عرض الشاشة: " + EncoderLabel(Settings.Encoder) + (Settings.Multicast ? " · جماعي" : " · فردي");

    static string EncoderLabel(string? encoder) => encoder switch
    {
        "h264_qsv" => "Intel Quick Sync",
        "h264_amf" => "AMD",
        "h264_nvenc" => "NVIDIA",
        _ => "المعالج",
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
    }

    public void Shutdown()
    {
        _cursor.Stop();
        _caster.Stop();
        _viewer.Stop();
    }

    void RefreshStatus()
    {
        Raise(nameof(CasterText), nameof(CasterOk), nameof(TeacherIps), nameof(CountText), nameof(OnlineCount), nameof(HelpCount), nameof(HelpText),
               nameof(WrongPasswordCount), nameof(WrongPasswordText), nameof(WrongPasswordHint));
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
        var item = FindSeat(mac, hello.PcName, hello.User, out var seat);
        if (item?.Session is { Closed: false } live && live != s && OtherSession(live.Hello, hello))
        {
            // Two seats of a multiseat PC signed in with the same Windows account: both would claim this tile and
            // push each other off every 2 s. The one already here stays; the other is told to wait (30 s retries).
            Log.Info($"{item.PcLabel}: session {hello.Session} uses the same account ({hello.User}) as session {live.Hello.Session}; turned away");
            item.Note = DuplicateNotePrefix + $" ({hello.User}): " +
                        "اجعل لكل مقعد حساباً خاصاً به، وإلا يظهر مقعد واحد فقط.";
            item.DuplicateAt = DateTime.Now;
            _ = TurnAwayAsync(s);
            return;
        }
        if (item is null)
        {
            item = new StudentItem(hello.PcName, mac) { Seat = seat };
            Insert(item);
            AutoPlace(item);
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
        item.Session = s;
        item.Ip = s.RemoteIp.ToString();
        item.User = hello.User;
        item.Version = hello.Version;
        item.Note = null;
        item.WrongPasswordAt = null;
        item.SeatStopped = false; // the agent reports it within 10 s (activity)
        CheckUpgrade(item);
        item.LastSeen = DateTime.Now;
        item.ApplyState(hello.State);
        item.Online = true;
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
    /// Returns null when a new tile is needed, with <paramref name="seat"/> the seat to give it.
    /// </summary>
    StudentItem? FindSeat(string? mac, string pcName, string? user, out string? seat)
    {
        seat = null;
        user = string.IsNullOrWhiteSpace(user) ? null : user!.Trim();
        var same = mac is null || user is null ? new List<StudentItem>() : Students.Where(x => x.Mac == mac).ToList();
        if (same.Count == 0) return Find(mac, pcName);

        var mine = same.FirstOrDefault(x => SameUser(x.Seat, user));
        if (mine is not null) return mine;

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
                if (same.Any(x => x.Seat is not null)) MakeSeat(whole, user!);
                return whole;
            }
        }
        seat = user;
        return null;
    }

    const string DuplicateNotePrefix = "مقعدان على هذا الحاسوب يستعملان نفس حساب ويندوز";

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
        else if (state.Viewing)
            await Send(item, MsgType.ShareStop);

        if (item.DesiredLocked && !state.Locked)
            await SendLockAsync(item);
        else if (!item.DesiredLocked && state.Locked)
            await Send(item, MsgType.Unlock);

        await SendRestrictionsAsync(item);
        if (Settings.Thumbnails) await SendThumbStartAsync(item);

        foreach (var offer in item.PendingFiles.Values.ToList())
            await SendOfferAsync(item, offer);
        if (item.PendingUpgrade is { } upgrade)
        {
            if (OtherSeatUpgrading(item)) item.Progress = OtherSeatText;
            else await SendUpgradeAsync(item, upgrade);
        }
        if (RegisterId is not null && _registerTargets.Contains(item)) await SendRegisterAsync(item);
        _ = PreloadLockImageAsync(item);

        // A seat of a multiseat PC that is taking the quiz, seen for the first time (or split from the PC's tile
        // during the quiz): the teacher sent the quiz to that PC, so this seat gets it too.
        if (Quiz is { } q && q.RowFor(item) is null && item.Mac is not null && q.Rows.Any(r => r.Pc.Mac == item.Mac))
        {
            Log.Info($"{item.PcLabel}: new seat of a PC taking the quiz; quiz sent to it too");
            q.Report.Changed(q.AddRow(item));
        }

        // Off the Wi-Fi when the quiz ended: its answers come in first (the PC sends them again on connecting and keeps
        // them until confirmed), then the quiz closes there too.
        if (state.QuizId is { } shown && shown != Quiz?.Id && _endedQuizzes.Any(e => e.Id == shown))
            await Send(item, MsgType.QuizStop, new QuizSubmitPayload { QuizId = shown });

        // Rebooted during the quiz: give it back with the answers already given.
        if (Quiz is { } quiz && quiz.RowFor(item) is { Submitted: false } row)
        {
            if (state.QuizId != quiz.Id) await Send(item, MsgType.QuizStart, quiz.PayloadFor(row));
            // Only the Wi-Fi dropped: time may have been added meanwhile.
            else if (quiz.EndsAt is not null) await Send(item, MsgType.QuizTime, new QuizTimePayload { QuizId = quiz.Id, SecondsLeft = quiz.SecondsLeft });
        }
    }

    void OnSessionClosed(StudentSession s)
    {
        var item = Students.FirstOrDefault(x => x.Session == s);
        if (item is null) return;
        item.Session = null;
        item.Online = false;
        if (_viewWindow?.Item == item) _viewer.Stop();
        item.LastSeen = DateTime.Now;
        Remember(item);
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
                    item.ApplyState(env.Data<StudentState>());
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
                        _viewWindow.OnEnded(r.Message ?? "تعذر عرض شاشة التلميذ");
                    }
                    if (r.Command == MsgType.Upgrade) OnUpgradeResult(item, r);
                    if (!r.Ok) item.Note = r.Message;
                    else if (r.Command == MsgType.ShareStart) item.Note = null;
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
                case MsgType.RegisterNames:
                    OnRegisterNames(item, env.Data<RegisterNamesPayload>());
                    break;
                case MsgType.QuizName:
                    var name = env.Data<QuizNamePayload>();
                    AckQuiz(item, name.QuizId, name.Seq);
                    if (QuizFor(name.QuizId, item, "name") is { } q1 && q1.RowFor(item) is { } nameRow)
                    {
                        nameRow.Name = name.Name.Trim();
                        q1.Report.Changed(nameRow);
                    }
                    break;
                case MsgType.QuizAnswer:
                    var answer = env.Data<QuizAnswerPayload>();
                    AckQuiz(item, answer.QuizId, answer.Seq);
                    if (QuizFor(answer.QuizId, item, "answer") is { } q2 && q2.RowFor(item) is { } answerRow && answerRow.IsNewest(answer.QuestionId, answer.Seq))
                    {
                        q2.Answer(answerRow, answer.QuestionId,
                            answer.AnswerIds ?? (answer.AnswerId.Length > 0 ? new List<string> { answer.AnswerId } : new List<string>()));
                        q2.Report.Changed(answerRow);
                    }
                    break;
                case MsgType.QuizSubmit:
                    var submit = env.Data<QuizSubmitPayload>();
                    AckQuiz(item, submit.QuizId, submit.Seq);
                    if (QuizFor(submit.QuizId, item, "hand-in") is { } q3 && q3.RowFor(item) is { } doneRow)
                    {
                        doneRow.TimedOut = submit.TimeUp;
                        if (!doneRow.Submitted) doneRow.SubmittedAt = DateTime.Now; // not again when resent after a Wi-Fi drop
                        doneRow.Submitted = true;
                        q3.Report.Changed(doneRow);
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
        Activity = $"تم قفل {targets.Count(t => t.Online)} حاسوب";
    }

    public async Task UnlockAsync(IReadOnlyList<StudentItem> targets)
    {
        foreach (var t in targets) t.DesiredLocked = false;
        await Task.WhenAll(targets.Where(t => t.Online).Select(t => Send(t, MsgType.Unlock)));
        Activity = $"تم فتح {targets.Count(t => t.Online)} حاسوب";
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
        if (ScreenCaster.FfmpegPath is null) return "ffmpeg.exe غير موجود بجانب برنامج الأستاذ — أعد التثبيت.";
        _separateCursor = Settings.SeparateCursor && targets.Where(t => t.Online).All(CanDrawCursor);
        _cursorPeers.Clear();
        try
        {
            StartCaster();
        }
        catch (Exception ex)
        {
            Log.Error("Screen capture could not start", ex);
            return "تعذر بدء التقاط الشاشة: " + ex.Message;
        }

        IsSharing = true;
        foreach (var t in targets) t.DesiredViewing = true;
        var online = targets.Where(t => t.Online).ToList();
        await Task.WhenAll(online.Select(SendShareAsync));
        Activity = $"شاشتك معروضة على {online.Count} حاسوب";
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
        Activity = "توقف التقاط الشاشة: " + error;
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
            ScreenWidth = screen.Width,
            ScreenHeight = screen.Height,
        });
    }

    // ---------------------------------------------------------------- mouse pointer while sharing

    /// <summary>Student programs before this version draw no pointer of their own.</summary>
    static readonly Version SeparateCursorSince = new(1, 3, 14);

    static bool CanDrawCursor(StudentItem s) => System.Version.TryParse(s.Version, out var v) && v >= SeparateCursorSince;

    public const string OldStudentsCursorNote =
        "بعض الحواسيب عليها برنامج تلميذ قديم: يبقى مؤشر الفأرة داخل الصورة. حدّث برنامج التلميذ لحركة أنعم.";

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
        if (!IsSharing) return null;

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
            Activity = "تعذر إعادة تشغيل التقاط الشاشة: " + ex.Message;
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

    public async Task StopShareAsync()
    {
        IsSharing = false;
        var viewers = Students.Where(s => s.DesiredViewing || s.Viewing).ToList();
        foreach (var s in viewers) s.DesiredViewing = false;
        await Task.WhenAll(viewers.Where(s => s.Online).Select(s => Send(s, MsgType.ShareStop)));
        _cursor.Stop();
        _cursorPeers.Clear();
        _caster.Stop();
        Activity = "توقف عرض الشاشة";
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
        Activity = $"تم إرسال أمر التنظيف إلى {online.Count} حاسوب";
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

    public string ClassText => CurrentClass is null ? "" : "الفوج: " + CurrentClass.Name;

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
        Activity = $"الحضور: {record.Present.Count} حاضر، {record.Absent.Count} غائب ({cls.Name})";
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
        Activity = $"تسجيل التلاميذ ({cls.Name}) على {online.Count} حاسوب";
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

    /// <summary>New room shape: the teacher's places, in their order; the PCs fill them in the current order.</summary>
    public void SetRoomLayout(string shape, IList<int> sides, IList<RoomPlace> places, bool placeAll)
    {
        Settings.Room = new RoomLayout { Shape = shape, Count = places.Count, Sides = sides.ToList(), Places = RoomShape.Normalize(places) };
        if (placeAll)
        {
            foreach (var s in Students) s.RoomX = s.RoomY = null;
            foreach (var s in Students) AutoPlace(s);
        }
        else
        {
            foreach (var s in Students.Where(s => s.RoomX is null)) AutoPlace(s);
        }
        SaveRoomPositions();
    }

    /// <summary>A PC without a place: the first free place of the plan, else a row under it.</summary>
    void AutoPlace(StudentItem item)
    {
        if (Settings.Room is not { } room || item.RoomX is not null) return;
        var free = room.Places.FirstOrDefault(p => !Students.Any(s => s != item && IsAt(s, p.X, p.Y)));
        if (free is not null)
        {
            item.RoomX = free.X;
            item.RoomY = free.Y;
            return;
        }
        double y = Math.Max(room.Places.Count == 0 ? 0 : room.Places.Max(p => p.Y), Students.Where(s => s.RoomY is not null).Select(s => s.RoomY!.Value).DefaultIfEmpty(0).Max()) + 1.5;
        double x = 0;
        while (Students.Any(s => s != item && IsAt(s, x, y))) x++;
        item.RoomX = x;
        item.RoomY = y;
    }

    static bool IsAt(StudentItem s, double x, double y) =>
        s.RoomX is { } sx && s.RoomY is { } sy && Math.Abs(sx - x) < 0.5 && Math.Abs(sy - y) < 0.5;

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
            if (value && Settings.Room is not null)
                foreach (var s in Students.Where(s => s.RoomX is null)) AutoPlace(s);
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

    public async Task RunAsync(IReadOnlyList<StudentItem> targets, RunPayload run)
    {
        Settings.RecentRuns.RemoveAll(r => r.Kind == run.Kind && r.Target == run.Target && r.Arguments == run.Arguments);
        Settings.RecentRuns.Insert(0, run);
        if (Settings.RecentRuns.Count > 15) Settings.RecentRuns.RemoveRange(15, Settings.RecentRuns.Count - 15);
        Settings.Save();

        var online = targets.Where(t => t.Online).ToList();
        foreach (var t in online) t.Note = null;
        await Task.WhenAll(online.Select(t => Send(t, MsgType.Run, run)));
        Activity = $"تم التشغيل على {online.Count} حاسوب";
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
            PowerAction.Restart => "إعادة تشغيل",
            PowerAction.Logoff => "تسجيل خروج",
            _ => "إيقاف تشغيل",
        };
        Activity = $"{verb} {online.Count} حاسوب";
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
        Activity = $"{(frozen ? "إعادة التشغيل مع التجميد" : "إعادة التشغيل بدون تجميد")} {online.Count} حاسوب";
    }

    // ---------------------------------------------------------------- files

    public async Task SendFilesAsync(IReadOnlyList<StudentItem> targets, IReadOnlyList<string> paths, string destination, bool overwrite)
    {
        var offer = _files.Offer(paths, destination, overwrite);
        foreach (var t in targets)
        {
            t.PendingFiles[offer.Id] = offer;
            t.Progress = t.Online ? "إرسال الملفات..." : "الملفات في الانتظار (غير متصل)";
        }
        await Task.WhenAll(targets.Where(t => t.Online).Select(t => SendOfferAsync(t, offer)));
        long size = offer.Files.Sum(f => f.Size);
        Activity = $"إرسال {offer.Files.Count} ملف ({size / 1048576.0:0.#} م.ب) إلى {targets.Count} حاسوب";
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
    };

    void OnFileProgress(StudentItem item, FileProgressPayload p)
    {
        if (item.PendingUpgrade?.Offer.Id == p.Id)
        {
            if (p.Error is not null) EndUpgrade(item, "لم يُستلم التحديث: " + p.Error);
            else item.Progress = p.Done ? "تثبيت التحديث..." : $"تحميل التحديث {p.Percent}%";
            return;
        }
        if (!item.PendingFiles.ContainsKey(p.Id)) return;
        if (p.Error is not null)
        {
            item.PendingFiles.Remove(p.Id);
            item.Progress = null;
            item.Note = "لم يُستلم الملف: " + p.Error;
        }
        else if (p.Done)
        {
            item.PendingFiles.Remove(p.Id);
            if (item.PendingFiles.Count > 0) return;
            const string done = "تم استلام الملفات";
            item.Progress = done;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (item.Progress == done) item.Progress = null;
            };
            timer.Start();
        }
        else item.Progress = $"استلام الملفات {p.Percent}%";
    }

    // ---------------------------------------------------------------- student program upgrade

    /// <summary>"1.2.1" from the setup's version information, null if it has none.</summary>
    public static string? SetupVersion(string setupPath) => ShortVersion(FileVersionInfo.GetVersionInfo(setupPath).FileVersion);

    public static bool IsStudentSetup(string setupPath) =>
        string.Equals(FileVersionInfo.GetVersionInfo(setupPath).OriginalFilename?.Trim(), "TeacherHelper-Student-Setup.exe", StringComparison.OrdinalIgnoreCase);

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
            t.Progress = t.Online ? "إرسال التحديث..." : "التحديث في الانتظار (غير متصل)";
        }
        var sends = new List<Task<bool>>();
        foreach (var t in wanted.Where(t => t.Online))
        {
            if (OtherSeatUpgrading(t)) t.Progress = OtherSeatText;
            else sends.Add(SendUpgradeAsync(t, upgrade)); // marks it sent at once, before the next seat is looked at
        }
        await Task.WhenAll(sends);
        Activity = $"تحديث برنامج التلميذ{(version is null ? "" : " إلى " + version)} على {wanted.Count} حاسوب";
        return wanted.Count;
    }

    const string OtherSeatText = "التحديث عبر مقعد آخر من نفس الحاسوب...";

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
        return Send(item, MsgType.Upgrade, new UpgradePayload
        {
            Offer = OfferFor(item.Session, upgrade.Offer),
            Sha256 = upgrade.Sha256,
            Version = upgrade.Version,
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
                next.Progress = "إرسال التحديث...";
                _ = SendUpgradeAsync(next, upgrade!);
            }
            return;
        }
        item.UpgradeStarted = true;
        item.Progress = "تثبيت التحديث...";
    }

    /// <summary>On every hello: the new version means done; the old one after the setup started means it failed.</summary>
    void CheckUpgrade(StudentItem item)
    {
        if (item.PendingUpgrade is not { } upgrade) return;
        if (upgrade.Version is not null && ShortVersion(item.Version) == upgrade.Version)
        {
            if (item.UpgradeSent && item.Mac is not null && Students.Any(o => o != item && o.Mac == item.Mac))
                CheckSeatsLater(item);
            EndUpgrade(item, "تم التحديث إلى " + upgrade.Version);
        }
        else if (item.UpgradeStarted)
            EndUpgrade(item, upgrade.Version is null ? "انتهى التحديث"
                : @"لم يكتمل التحديث (السجل على الحاسوب: C:\ProgramData\TeacherHelper\upgrade-setup.log)");
    }

    // ---- multiseat PCs after an update: the setup closed the agent in every seat, but only the seat that ran it
    // gets it back at once (the others at their next sign-in). Those seats are marked and the teacher is offered a
    // restart of these PCs.

    // MultiSeat's "Stop" only disconnects a seat, so stopping and starting it again is not a new sign-in.
    const string SeatRestartNote = "تم تحديث البرنامج على هذا الحاسوب. يعود إلى هذا المقعد بعد إعادة تشغيل الحاسوب أو تسجيل الخروج ثم الدخول " +
                                   "(إيقاف المقعد وتشغيله لا يكفي).";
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
        Activity = "حواسيب متعددة المقاعد تحتاج إعادة تشغيل بعد التحديث: " + string.Join("، ", restart.Select(p => p.PcName));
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
            KeyboardsFrArOnly = Settings.KeyboardsFrArOnly,
            KeyboardsAddFrAr = Settings.KeyboardsAddFrAr,
            AllowedSsids = Settings.AllowedSsids.ToList(),
            WifiWarning = Settings.WifiWarning,
            WifiReturnSeconds = Settings.WifiReturnSeconds,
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
        var from = string.IsNullOrEmpty(e.FromSsid) ? "قطع الواي فاي" : $"غيّر الشبكة إلى «{e.FromSsid}»";
        item.Note = e.Returned ? $"{from} ({at}) — أُرجع تلقائياً" : $"{from} ({at}) — لم يُرجع";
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
            Activity = $"{item.DisplayName} يطلب المساعدة";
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
        if (!item.Online || item.Session is null) return "هذا الحاسوب غير متصل.";
        if (ScreenCaster.FfmpegPath is null) return "ffmpeg.exe غير موجود — أعد تثبيت برنامج الأستاذ.";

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
            return "تعذر فتح منفذ المشاهدة: " + ex.Message;
        }

        if (_viewWindow is null)
        {
            _viewWindow = new StudentViewWindow(this, item) { Owner = System.Windows.Application.Current?.MainWindow };
            _viewWindow.Closed += (_, _) =>
            {
                var watched = _viewWindow?.Item;
                _viewWindow = null;
                _viewer.Stop();
                if (watched is not null && watched.Online) _ = Send(watched, MsgType.ViewStop);
            };
        }
        _viewWindow.Watch(item, _viewer.Bitmap, control);
        LowerHand(item);

        bool sent = await Send(item, MsgType.ViewStart, new ViewStartPayload
        {
            Host = item.Session.LocalIp.ToString(),
            Port = Ports.View,
            Token = token,
            // One PC at a time, so it may use more of the Wi-Fi than the class-wide share: sharp text, smooth control.
            Fps = 15,
            MaxHeight = 1080,
            BitrateKbps = 2500,
            ShowNotice = Settings.ShowViewNotice,
            AllowControl = true,
        });
        if (!sent) return "تعذر الاتصال بالحاسوب.";
        Activity = $"مشاهدة شاشة {item.DisplayName}";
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
        foreach (var t in targets) session.AddRow(t);
        Quiz = session;
        Raise(nameof(Quiz));
        var online = targets.Where(t => t.Online).ToList();
        await Task.WhenAll(online.Select(t => Send(t, MsgType.QuizStart, session.PayloadFor(session.RowFor(t)!))));
        Activity = $"تم إرسال الاختبار إلى {online.Count} حاسوب";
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
        return Send(row.Pc, MsgType.QuizStart, Quiz.PayloadFor(row));
    }

    /// <summary>Text size on the student PCs, changed during the quiz (also for those that join later).</summary>
    public async Task SetQuizFontAsync(int percent)
    {
        if (Quiz is not { } quiz) return;
        quiz.Setup.FontPercent = percent;
        Settings.LastQuizSetup.FontPercent = percent;
        Settings.Save();
        var font = new QuizFontPayload { QuizId = quiz.Id, FontPercent = percent };
        await Task.WhenAll(quiz.Rows.Where(r => r.Pc.Online && !r.Submitted).Select(r => Send(r.Pc, MsgType.QuizFont, font)));
        Activity = $"حجم الخط عند التلاميذ: {percent}%";
    }

    /// <summary>
    /// More time for the whole class. PCs that were stopped by the end of the time get the quiz back, with their
    /// answers; PCs that are off get the new time when they reconnect.
    /// </summary>
    public async Task AddQuizTimeAsync(int minutes)
    {
        if (Quiz is not { } quiz) return;
        quiz.AddTime(minutes);
        var time = new QuizTimePayload { QuizId = quiz.Id, SecondsLeft = quiz.SecondsLeft };
        var sends = new List<Task<bool>>();
        foreach (var row in quiz.Rows.Where(r => r.Pc.Online))
        {
            if (row.Submitted && row.TimedOut)
            {
                row.Submitted = false;
                row.TimedOut = false;
                sends.Add(Send(row.Pc, MsgType.QuizStart, quiz.PayloadFor(row)));
            }
            else if (!row.Submitted) sends.Add(Send(row.Pc, MsgType.QuizTime, time));
        }
        await Task.WhenAll(sends);
        Activity = $"تمت إضافة {minutes} دقيقة للاختبار";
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

    public async Task StopQuizAsync()
    {
        var session = Quiz;
        if (session is null) return;
        Quiz = null;
        Raise(nameof(Quiz));
        session.EndedAt = DateTime.Now;
        _endedQuizzes.RemoveAll(e => DateTime.Now - e.EndedAt > LateQuizAnswers);
        _endedQuizzes.Add(session);
        session.Report.SaveNow();
        await Task.WhenAll(session.Rows.Where(r => r.Pc.Online)
            .Select(r => Send(r.Pc, MsgType.QuizStop, new QuizSubmitPayload { QuizId = session.Id })));
        Activity = "انتهى الاختبار";
    }
}
