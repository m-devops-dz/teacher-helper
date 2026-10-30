using System.Collections.ObjectModel;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Threading;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>Holds the classroom state and implements every toolbar action.</summary>
public sealed class TeacherController : ObservableObject
{
    const int ShareBatchSize = 3;
    static readonly TimeSpan ShareBatchDelay = TimeSpan.FromSeconds(1.5);

    readonly Dispatcher _ui;
    readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    ClassServer? _server;
    string? _lockImageHash;
    byte[]? _lockImage;
    bool _isSharing, _sunshineRunning, _busy;
    string _activity = "";

    public TeacherController(Dispatcher ui)
    {
        _ui = ui;
        Settings = TeacherSettings.Load();
        LoadLockImage();
        foreach (var known in Settings.Students)
            Insert(new StudentItem(known.PcName) { Alias = known.Alias, Ip = known.LastIp, User = known.LastUser });
        _statusTimer.Tick += (_, _) => RefreshStatus();
    }

    public ObservableCollection<StudentItem> Students { get; } = new();
    public TeacherSettings Settings { get; }

    public double TileWidth
    {
        get => Settings.TileWidth;
        set
        {
            var v = Math.Clamp(value, 140, 420);
            if (v == Settings.TileWidth) return;
            Settings.TileWidth = v;
            Raise(nameof(TileWidth), nameof(TileHeight));
        }
    }

    public double TileHeight => Math.Round(TileWidth * 0.6);

    public bool IsSharing { get => _isSharing; private set => Set(ref _isSharing, value); }
    public bool Busy { get => _busy; private set => Set(ref _busy, value); }

    /// <summary>Progress / result of the last action, shown in the status bar.</summary>
    public string Activity { get => _activity; set => Set(ref _activity, value); }

    public int OnlineCount => Students.Count(s => s.Online);
    public string CountText => $"المتصلون: {OnlineCount} / {Students.Count}";

    public string TeacherIps
    {
        get
        {
            var ips = ClassServer.LocalAddresses().Select(u => u.Address.ToString()).Distinct().ToList();
            return ips.Count == 0 ? "لا توجد شبكة" : "عنوان الأستاذ: " + string.Join("، ", ips);
        }
    }

    public string SunshineText =>
        !Sunshine.IsInstalled ? "Sunshine غير مثبت" : _sunshineRunning ? "Sunshine يعمل" : "Sunshine متوقف";

    public bool SunshineOk => _sunshineRunning;

    public void Start()
    {
        _server = new ClassServer(Settings.ClassPassword ?? Defaults.ClassPassword, Settings.TeacherName, _ui);
        _server.SessionOpened += OnSessionOpened;
        _server.SessionClosed += OnSessionClosed;
        _server.MessageReceived += OnMessage;
        _server.Start();
        RefreshStatus();
        _statusTimer.Start();
    }

    void RefreshStatus()
    {
        _sunshineRunning = Sunshine.IsRunning();
        Raise(nameof(SunshineText), nameof(SunshineOk), nameof(TeacherIps), nameof(CountText), nameof(OnlineCount));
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
        item.PendingPair?.TrySetResult(new ResultPayload(MsgType.Pair, false, "انقطع الاتصال"));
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
                    if (r.Command == MsgType.Pair) item.PendingPair?.TrySetResult(r);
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
            if (await Send(item, MsgType.LockImage, new LockImagePayload(_lockImageHash, Convert.ToBase64String(_lockImage!))))
                item.LockImageHash = _lockImageHash;
        }
        await Send(item, MsgType.Lock, new LockPayload(Settings.LockText, Settings.LockFontSize, _lockImageHash));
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

    public async Task StartShareAsync(IReadOnlyList<StudentItem> targets)
    {
        IsSharing = true;
        foreach (var t in targets) t.DesiredViewing = true;

        // Start in small batches so 15 video streams do not hit the Wi-Fi in the same second.
        var online = targets.Where(t => t.Online).ToList();
        for (int i = 0; i < online.Count; i += ShareBatchSize)
        {
            if (!IsSharing) return;
            await Task.WhenAll(online.Skip(i).Take(ShareBatchSize).Select(SendShareAsync));
            Activity = $"بدء عرض الشاشة: {Math.Min(i + ShareBatchSize, online.Count)} / {online.Count}";
            if (i + ShareBatchSize < online.Count) await Task.Delay(ShareBatchDelay);
        }
        Activity = $"شاشتك معروضة على {online.Count} حاسوب";
    }

    Task<bool> SendShareAsync(StudentItem item)
    {
        var p = Settings.Preset;
        var host = item.Session?.LocalIp.ToString() ?? "";
        return Send(item, MsgType.ShareStart, new SharePayload(host, Settings.StreamApp, p.Width, p.Height, p.Fps, p.BitrateKbps));
    }

    public async Task StopShareAsync()
    {
        IsSharing = false;
        var viewers = Students.Where(s => s.DesiredViewing || s.Viewing).ToList();
        foreach (var s in viewers) s.DesiredViewing = false;
        await Task.WhenAll(viewers.Where(s => s.Online).Select(s => Send(s, MsgType.ShareStop)));
        Activity = "توقف عرض الشاشة";
    }

    public int ViewerTargetCount => Students.Count(s => s.DesiredViewing);

    // ---------------------------------------------------------------- clean desktop

    public async Task CleanAsync(IReadOnlyList<StudentItem> targets)
    {
        var request = new CleanPayload(Settings.AlwaysClose.ToArray(), Settings.ProtectedApps.ToArray());
        var online = targets.Where(t => t.Online).ToList();
        await Task.WhenAll(online.Select(t => Send(t, MsgType.Clean, request)));
        if (Settings.LockAfterClean) await LockAsync(targets);
        Activity = $"تم إرسال أمر التنظيف إلى {online.Count} حاسوب";
    }

    // ---------------------------------------------------------------- pairing

    /// <summary>
    /// One-time Moonlight ↔ Sunshine pairing: the student starts "moonlight pair" with a PIN and we hand the
    /// same PIN to Sunshine through its local API. Done one PC at a time (Sunshine keeps one pending request).
    /// </summary>
    public async Task PairAsync(IReadOnlyList<StudentItem> targets)
    {
        if (Busy) return;
        Busy = true;
        int ok = 0, failed = 0;
        try
        {
            var online = targets.Where(t => t.Online).ToList();
            for (int i = 0; i < online.Count; i++)
            {
                var item = online[i];
                Activity = $"إقران {item.DisplayName} ({i + 1} / {online.Count})...";
                if (await PairOneAsync(item)) ok++; else failed++;
            }
            Activity = $"الإقران: نجح {ok}، فشل {failed}";
        }
        catch (SunshineAuthException)
        {
            Activity = "اسم المستخدم أو كلمة سر Sunshine غير صحيحة — راجع الإعدادات";
        }
        finally
        {
            Busy = false;
        }
    }

    async Task<bool> PairOneAsync(StudentItem item)
    {
        if (item.Session is null) return false;
        var pin = RandomNumberGenerator.GetInt32(0, 10000).ToString("D4");
        var done = new TaskCompletionSource<ResultPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        item.PendingPair = done;
        try
        {
            if (!await Send(item, MsgType.Pair, new PairPayload(item.Session.LocalIp.ToString(), pin))) return false;

            // Wait until Moonlight's request reaches Sunshine, then submit the PIN.
            bool accepted = false;
            for (int attempt = 0; attempt < 12 && !accepted && !done.Task.IsCompleted; attempt++)
            {
                await Task.Delay(1500);
                try { accepted = await Sunshine.SendPinAsync(Settings, pin, item.DisplayName); }
                catch (SunshineAuthException) { throw; }
                catch (Exception ex) { Log.Error("Sunshine PIN request failed", ex); }
            }

            var result = await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
            if (result.Ok)
            {
                item.Paired = true;
                item.Note = null;
            }
            else
            {
                item.Note = result.Message ?? "فشل الإقران";
            }
            return result.Ok;
        }
        catch (TimeoutException)
        {
            item.Note = "انتهت مهلة الإقران";
            return false;
        }
        finally
        {
            item.PendingPair = null;
        }
    }

    // ---------------------------------------------------------------- list management

    public void Rename(StudentItem item, string? alias)
    {
        item.Alias = string.IsNullOrWhiteSpace(alias) ? null : alias.Trim();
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
