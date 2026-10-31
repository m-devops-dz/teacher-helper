using System.Collections.ObjectModel;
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
    readonly FileServer _files = new();
    ClassServer? _server;
    int _thumbWidth;
    string? _lockImageHash;
    byte[]? _lockImage;
    bool _isSharing, _detecting;
    string _activity = "";

    public TeacherController(Dispatcher ui)
    {
        _ui = ui;
        Settings = TeacherSettings.Load();
        LoadLockImage();
        foreach (var known in Settings.Students)
        {
            Insert(new StudentItem(known.PcName, known.Mac)
            {
                Alias = known.Alias, Ip = known.LastIp, User = known.LastUser, LastSeen = known.LastSeen,
            });
        }
        _thumbWidth = ThumbWidth;
        _statusTimer.Tick += (_, _) => RefreshStatus();
        // Zooming changes the tile size: ask for sharper / smaller thumbnails once the zoom settles.
        _thumbTimer.Tick += (_, _) =>
        {
            _thumbTimer.Stop();
            if (ThumbWidth == _thumbWidth) return;
            _thumbWidth = ThumbWidth;
            ApplyThumbnails();
        };
        _caster.Crashed += error => _ui.BeginInvoke(new Action(() => OnCasterCrashed(error)));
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
            Settings.Save();
            Resort();
            Raise(nameof(SortBy));
        }
    }

    /// <summary>The quiz in progress (null when none).</summary>
    public QuizSession? Quiz { get; private set; }

    public bool IsSharing { get => _isSharing; private set => Set(ref _isSharing, value); }

    /// <summary>Progress / result of the last action, shown in the status bar.</summary>
    public string Activity { get => _activity; set => Set(ref _activity, value); }

    public int OnlineCount => Students.Count(s => s.Online);
    public string CountText => $"المتصلون: {OnlineCount} / {Students.Count}";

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

    public void Start()
    {
        _server = new ClassServer(Settings.ClassPassword ?? Defaults.ClassPassword, Settings.TeacherName, _ui);
        _server.SessionOpened += OnSessionOpened;
        _server.SessionClosed += OnSessionClosed;
        _server.MessageReceived += OnMessage;
        _server.Start();
        RefreshStatus();
        _statusTimer.Start();
        _ = DetectHardwareAsync();
    }

    public void Shutdown() => _caster.Stop();

    void RefreshStatus() =>
        Raise(nameof(CasterText), nameof(CasterOk), nameof(TeacherIps), nameof(CountText), nameof(OnlineCount));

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
        var item = Find(mac, hello.PcName);
        if (item is null)
        {
            item = new StudentItem(hello.PcName, mac);
            Insert(item);
        }
        else
        {
            item.PcName = hello.PcName; // renamed PC: same MAC, new name
            item.Mac ??= mac;
        }

        if (item.Session is { } old && old != s) old.Close();
        item.Session = s;
        item.Ip = s.RemoteIp.ToString();
        item.User = hello.User;
        item.Note = null;
        item.LastSeen = DateTime.Now;
        item.ApplyState(hello.State);
        item.Online = true;
        Remember(item);
        Reposition(item);
        RefreshStatus();
        Quiz?.RowFor(item)?.Refresh();

        _ = ReapplyAsync(item, hello.State);
    }

    /// <summary>
    /// The MAC address identifies a PC; the name is only used for PCs saved before MACs were recorded
    /// (two cloned PCs with the same name stay two tiles).
    /// </summary>
    StudentItem? Find(string? mac, string pcName) =>
        (mac is null ? null : Students.FirstOrDefault(x => x.Mac == mac))
        ?? Students.FirstOrDefault(x => (x.Mac is null || mac is null) && x.PcName.Equals(pcName, StringComparison.OrdinalIgnoreCase));

    static string? NormalizeMac(string? mac)
    {
        var m = (mac ?? "").Trim().ToUpperInvariant().Replace(':', '-');
        return m.Replace("-", "").Trim('0').Length == 0 ? null : m;
    }

    static bool Same(KnownStudent k, StudentItem item) =>
        k.Mac is not null && item.Mac is not null
            ? k.Mac == item.Mac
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

        if (Settings.Thumbnails) await SendThumbStartAsync(item);

        foreach (var offer in item.PendingFiles.Values.ToList())
            await SendOfferAsync(item, offer);

        // Rebooted during the quiz: give it back with the answers already given.
        if (Quiz is { } quiz && quiz.RowFor(item) is { Submitted: false } row && state.QuizId != quiz.Id)
            await Send(item, MsgType.QuizStart, quiz.PayloadFor(row));
    }

    void OnSessionClosed(StudentSession s)
    {
        var item = Students.FirstOrDefault(x => x.Session == s);
        if (item is null) return;
        item.Session = null;
        item.Online = false;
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
                    break;
                case MsgType.Result:
                    var r = env.Data<ResultPayload>();
                    if (!r.Ok) item.Note = r.Message;
                    else if (r.Command == MsgType.ShareStart) item.Note = null;
                    break;
                case MsgType.Thumbnail:
                    if (Settings.Thumbnails) item.Thumbnail = QuizImages.Decode(env.Data<ThumbnailPayload>().Data);
                    break;
                case MsgType.FileProgress:
                    OnFileProgress(item, env.Data<FileProgressPayload>());
                    break;
                case MsgType.QuizName:
                    var name = env.Data<QuizNamePayload>();
                    if (Quiz is { } q1 && name.QuizId == q1.Id && q1.RowFor(item) is { } nameRow) nameRow.Name = name.Name.Trim();
                    break;
                case MsgType.QuizAnswer:
                    var answer = env.Data<QuizAnswerPayload>();
                    if (Quiz is { } q2 && answer.QuizId == q2.Id && q2.RowFor(item) is { } answerRow)
                        q2.Answer(answerRow, answer.QuestionId, answer.AnswerId);
                    break;
                case MsgType.QuizSubmit:
                    if (Quiz is { } q3 && env.Data<QuizSubmitPayload>().QuizId == q3.Id && q3.RowFor(item) is { } doneRow)
                    {
                        doneRow.Submitted = true;
                        if (q3.Quiz.ShowScore)
                            _ = Send(item, MsgType.QuizScore, new QuizScorePayload { QuizId = q3.Id, Score = doneRow.Score, Total = doneRow.Cells.Count });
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
        var order = StudentSort.For(Settings.SortBy);
        int i = 0;
        while (i < Students.Count && order.Compare(Students[i], item) < 0) i++;
        Students.Insert(i, item);
        Raise(nameof(CountText));
    }

    /// <summary>Moves (rather than remove + insert) so the tile keeps its selection.</summary>
    void Reposition(StudentItem item)
    {
        var order = StudentSort.For(Settings.SortBy);
        int from = Students.IndexOf(item), to = 0;
        for (int i = 0; i < Students.Count; i++)
            if (i != from && order.Compare(Students[i], item) < 0) to++;
        if (from >= 0 && from != to) Students.Move(from, to);
    }

    void Resort()
    {
        var sorted = Students.OrderBy(x => x, StudentSort.For(Settings.SortBy)).ToList();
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
        known.Alias = item.Alias;
        known.LastIp = item.Ip;
        known.LastUser = item.User;
        known.LastSeen = item.LastSeen;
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
        // The background image is sent once per PC and cached there (keeps the slow Wi-Fi free).
        if (_lockImageHash is not null && item.LockImageHash != _lockImageHash)
        {
            var image = new LockImagePayload { Hash = _lockImageHash, Data = Convert.ToBase64String(_lockImage!) };
            if (await Send(item, MsgType.LockImage, image))
                item.LockImageHash = _lockImageHash;
        }
        await Send(item, MsgType.Lock, new LockPayload
        {
            Text = Settings.LockText,
            FontSize = Settings.LockFontSize,
            ImageHash = _lockImageHash,
        });
    }

    public void LoadLockImage()
    {
        if (File.Exists(TeacherSettings.LockImagePath))
        {
            _lockImage = File.ReadAllBytes(TeacherSettings.LockImagePath);
            _lockImageHash = Crypto.Sha256Hex(_lockImage);
        }
        else
        {
            _lockImage = null;
            _lockImageHash = null;
        }
    }

    // ---------------------------------------------------------------- screen sharing

    /// <summary>Returns an error message, or null when sharing started.</summary>
    public async Task<string?> StartShareAsync(IReadOnlyList<StudentItem> targets)
    {
        if (ScreenCaster.FfmpegPath is null) return "ffmpeg.exe غير موجود بجانب برنامج الأستاذ — أعد التثبيت.";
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

    void StartCaster() =>
        _caster.Start(Settings.Preset, Settings.Multicast, Settings.Encoder ?? "libx264", Settings.Capture ?? "gdigrab");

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
        return Send(item, MsgType.ShareStart, new SharePayload
        {
            Host = item.Session.LocalIp.ToString(),
            Token = _caster.Token,
            ForceUnicast = !Settings.Multicast,
        });
    }

    public async Task StopShareAsync()
    {
        IsSharing = false;
        var viewers = Students.Where(s => s.DesiredViewing || s.Viewing).ToList();
        foreach (var s in viewers) s.DesiredViewing = false;
        await Task.WhenAll(viewers.Where(s => s.Online).Select(s => Send(s, MsgType.ShareStop)));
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
        return Send(item, MsgType.FileOffer, new FileOfferPayload
        {
            Id = offer.Id,
            Token = offer.Token,
            Host = item.Session.LocalIp.ToString(), // the teacher address this PC can reach
            Port = offer.Port,
            Files = offer.Files,
            Destination = offer.Destination,
            Overwrite = offer.Overwrite,
        });
    }

    void OnFileProgress(StudentItem item, FileProgressPayload p)
    {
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

    // ---------------------------------------------------------------- thumbnails

    Task<bool> SendThumbStartAsync(StudentItem item) =>
        Send(item, MsgType.ThumbStart, new ThumbStartPayload
        {
            Width = ThumbWidth,
            IntervalMs = Math.Max(1, Settings.ThumbnailSeconds) * 1000,
        });

    /// <summary>After the setting or the zoom changed: (re)start or stop the pictures on every PC.</summary>
    public void ApplyThumbnails()
    {
        foreach (var s in Students.Where(s => s.Online))
            _ = Settings.Thumbnails ? SendThumbStartAsync(s) : Send(s, MsgType.ThumbStop);
        if (!Settings.Thumbnails)
            foreach (var s in Students) s.Thumbnail = null;
    }

    // ---------------------------------------------------------------- quiz

    public async Task StartQuizAsync(Quiz quiz, IReadOnlyList<StudentItem> targets)
    {
        if (Quiz is not null) await StopQuizAsync();
        var session = new QuizSession(quiz);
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
        else row.Submitted = false;
        return Send(row.Pc, MsgType.QuizStart, Quiz.PayloadFor(row));
    }

    public async Task StopQuizAsync()
    {
        var session = Quiz;
        if (session is null) return;
        Quiz = null;
        Raise(nameof(Quiz));
        await Task.WhenAll(session.Rows.Where(r => r.Pc.Online)
            .Select(r => Send(r.Pc, MsgType.QuizStop, new QuizSubmitPayload { QuizId = session.Id })));
        Activity = "انتهى الاختبار";
    }
}
