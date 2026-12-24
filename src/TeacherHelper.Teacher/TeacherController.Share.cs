using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

// Sharing the teacher's screen or a student's, the mouse pointer that goes with it, and watching one student.
public sealed partial class TeacherController
{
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
}
