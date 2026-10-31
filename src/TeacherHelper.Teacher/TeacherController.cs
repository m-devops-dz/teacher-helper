using System.Collections.ObjectModel;
using System.Windows.Threading;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>Holds the classroom state and implements every toolbar action.</summary>
public sealed class TeacherController : ObservableObject
{
    readonly Dispatcher _ui;
    readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    readonly ScreenCaster _caster = new();
    ClassServer? _server;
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
            Insert(new StudentItem(known.PcName) { Alias = known.Alias, Ip = known.LastIp, User = known.LastUser });
        _statusTimer.Tick += (_, _) => RefreshStatus();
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
        }
    }

    public double TileHeight => Math.Round(TileWidth * 0.6);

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
        var item = Students.FirstOrDefault(x => x.PcName.Equals(hello.PcName, StringComparison.OrdinalIgnoreCase));
        if (item is null)
        {
            item = new StudentItem(hello.PcName);
            Insert(item);
        }

        if (item.Session is { } old && old != s) old.Close();
        item.Session = s;
        item.Ip = s.RemoteIp.ToString();
        item.User = hello.User;
        item.Note = null;
        item.ApplyState(hello.State);
        item.Online = true;
        Remember(item);
        RefreshStatus();

        _ = ReapplyAsync(item, hello.State);
    }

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
    }

    void OnSessionClosed(StudentSession s)
    {
        var item = Students.FirstOrDefault(x => x.Session == s);
        if (item is null) return;
        item.Session = null;
        item.Online = false;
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
        int i = 0;
        while (i < Students.Count && NaturalComparer.Instance.Compare(Students[i].DisplayName, item.DisplayName) < 0) i++;
        Students.Insert(i, item);
        Raise(nameof(CountText));
    }

    void Remember(StudentItem item)
    {
        var known = Settings.Students.FirstOrDefault(k => k.PcName.Equals(item.PcName, StringComparison.OrdinalIgnoreCase));
        if (known is null)
        {
            known = new KnownStudent { PcName = item.PcName };
            Settings.Students.Add(known);
        }
        known.Alias = item.Alias;
        known.LastIp = item.Ip;
        known.LastUser = item.User;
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
        Students.Remove(item);
        Insert(item);
        Remember(item);
    }

    public void Forget(StudentItem item)
    {
        if (item.Online) return;
        Students.Remove(item);
        Settings.Students.RemoveAll(k => k.PcName.Equals(item.PcName, StringComparison.OrdinalIgnoreCase));
        Settings.Save();
        Raise(nameof(CountText));
    }
}
