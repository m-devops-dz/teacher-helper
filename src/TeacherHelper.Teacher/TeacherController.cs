using System.Collections.ObjectModel;
using System.Diagnostics;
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
    readonly StudentViewer _viewer;
    StudentViewWindow? _viewWindow;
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
                Alias = known.Alias, Ip = known.LastIp, User = known.LastUser, LastSeen = known.LastSeen,
            });
        }
        _thumbWidth = ThumbWidth;
        _statusTimer.Tick += (_, _) =>
        {
            ExpireWrongPasswords();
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

    public void Start()
    {
        _server = new ClassServer(Settings.ClassPassword ?? Defaults.ClassPassword, Settings.TeacherName, _ui);
        _server.SessionOpened += OnSessionOpened;
        _server.SessionClosed += OnSessionClosed;
        _server.WrongPassword += OnWrongPassword;
        _server.MessageReceived += OnMessage;
        _server.Start();
        RefreshStatus();
        _statusTimer.Start();
        _ = DetectHardwareAsync();
    }

    public void Shutdown()
    {
        _caster.Stop();
        _viewer.Stop();
    }

    void RefreshStatus() =>
        Raise(nameof(CasterText), nameof(CasterOk), nameof(TeacherIps), nameof(CountText), nameof(OnlineCount), nameof(HelpCount), nameof(HelpText),
               nameof(WrongPasswordCount), nameof(WrongPasswordText), nameof(WrongPasswordHint));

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
        item.Version = hello.Version;
        item.Note = null;
        item.WrongPasswordAt = null;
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
        var item = Find(mac, name);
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

        await SendRestrictionsAsync(item);
        if (Settings.Thumbnails) await SendThumbStartAsync(item);

        foreach (var offer in item.PendingFiles.Values.ToList())
            await SendOfferAsync(item, offer);
        if (item.PendingUpgrade is { } upgrade) await SendUpgradeAsync(item, upgrade);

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
                    break;
                case MsgType.HelpRequest:
                    OnHelp(item, env.Data<HelpPayload>().Raised);
                    break;
                case MsgType.Activity:
                    var activity = env.Data<ActivityPayload>();
                    item.IdleSeconds = activity.IdleSeconds;
                    item.ForegroundApp = activity.ForegroundApp;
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
                case MsgType.QuizName:
                    var name = env.Data<QuizNamePayload>();
                    if (Quiz is { } q1 && name.QuizId == q1.Id && q1.RowFor(item) is { } nameRow) nameRow.Name = name.Name.Trim();
                    break;
                case MsgType.QuizAnswer:
                    var answer = env.Data<QuizAnswerPayload>();
                    if (Quiz is { } q2 && answer.QuizId == q2.Id && q2.RowFor(item) is { } answerRow)
                        q2.Answer(answerRow, answer.QuestionId,
                            answer.AnswerIds ?? (answer.AnswerId.Length > 0 ? new List<string> { answer.AnswerId } : new List<string>()));
                    break;
                case MsgType.QuizSubmit:
                    var submit = env.Data<QuizSubmitPayload>();
                    if (Quiz is { } q3 && submit.QuizId == q3.Id && q3.RowFor(item) is { } doneRow)
                    {
                        doneRow.TimedOut = submit.TimeUp;
                        if (!doneRow.Submitted) doneRow.SubmittedAt = DateTime.Now; // not again when resent after a Wi-Fi drop
                        doneRow.Submitted = true;
                        q3.Report.Changed(doneRow);
                        if (q3.Quiz.ShowScore)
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
        _caster.Start(Settings.StreamSettings, Settings.Multicast, Settings.Encoder ?? "libx264", Settings.Capture ?? "gdigrab");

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
            t.UpgradeStarted = false;
            t.Note = null;
            t.Progress = t.Online ? "إرسال التحديث..." : "التحديث في الانتظار (غير متصل)";
        }
        await Task.WhenAll(wanted.Where(t => t.Online).Select(t => SendUpgradeAsync(t, upgrade)));
        Activity = $"تحديث برنامج التلميذ{(version is null ? "" : " إلى " + version)} على {wanted.Count} حاسوب";
        return wanted.Count;
    }

    Task<bool> SendUpgradeAsync(StudentItem item, UpgradePayload upgrade)
    {
        if (item.Session is null) return Task.FromResult(false);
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
            EndUpgrade(item, null); // the PC's message becomes the note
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
            EndUpgrade(item, "تم التحديث إلى " + upgrade.Version);
        else if (item.UpgradeStarted)
            EndUpgrade(item, upgrade.Version is null ? "انتهى التحديث"
                : @"لم يكتمل التحديث (السجل على الحاسوب: C:\ProgramData\TeacherHelper\upgrade-setup.log)");
    }

    static void EndUpgrade(StudentItem item, string? note)
    {
        item.PendingUpgrade = null;
        item.UpgradeStarted = false;
        item.Progress = null;
        if (note is not null) item.Note = note;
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

    Task<bool> SendRestrictionsAsync(StudentItem item) =>
        Send(item, MsgType.Restrictions, new RestrictionsPayload
        {
            BlockCtrlAltDel = Settings.BlockCtrlAltDel,
            DisableTaskManager = Settings.DisableTaskManager,
            HideNetworkIcon = Settings.HideNetworkIcon,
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

    /// <summary>Opens (or switches) the viewer on this PC. Returns an error message, or null.</summary>
    public async Task<string?> WatchAsync(StudentItem item)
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
        _viewWindow.Watch(item, _viewer.Bitmap);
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

    public async Task StopQuizAsync()
    {
        var session = Quiz;
        if (session is null) return;
        Quiz = null;
        Raise(nameof(Quiz));
        session.Report.SaveNow();
        await Task.WhenAll(session.Rows.Where(r => r.Pc.Online)
            .Select(r => Send(r.Pc, MsgType.QuizStop, new QuizSubmitPayload { QuizId = session.Id })));
        Activity = "انتهى الاختبار";
    }
}
