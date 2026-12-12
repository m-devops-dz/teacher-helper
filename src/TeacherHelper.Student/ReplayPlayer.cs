using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// Plays the recorded share (<see cref="ShareRecorder"/>) in a normal ffplay window the student can move, resize and
/// close; it closes by itself at the end. A bar along the bottom of the video (<see cref="ReplayControls"/>) goes back
/// or forward 10 s and pauses (sent to ffplay as its own keys), or jumps to a point of the timeline (ffplay started
/// again there with -ss: its own seeking guesses the length of a recorded stream badly). When the teacher's pointer
/// was sent apart from the video it is drawn again: ffplay prints its clock (-stats), and the recorded position for
/// that video time is shown.
/// </summary>
sealed class ReplayPlayer
{
    static string Title => L.T("إعادة مشاهدة العرض");
    const uint WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101;

    readonly ShareRecorder _recording;
    readonly Dispatcher _ui;
    readonly DispatcherTimer _follow = new() { Interval = TimeSpan.FromMilliseconds(100) };
    Process? _proc;
    string? _ffplay;
    ShareCursorOverlay? _overlay;
    ReplayControls? _controls;
    IntPtr _window;
    ShareCursorPayload? _shown;
    double _videoTime = double.NaN;
    int _clockQueued;

    public ReplayPlayer(ShareRecorder recording, Dispatcher ui)
    {
        _recording = recording;
        _ui = ui;
        _follow.Tick += (_, _) => Follow();
    }

    public bool IsOpen => _proc is { HasExited: false };

    /// <summary>The student closed the player, or it reached the end (or failed).</summary>
    public event Action? Closed;

    public bool Open(string ffplay) => Start(ffplay, 0, null);

    /// <param name="at">Seconds from the start of the recording.</param>
    /// <param name="place">Where the video was (screen pixels), to open again at the same place and size.</param>
    bool Start(string ffplay, double at, Native.RECT? place)
    {
        if (!File.Exists(ShareRecorder.FilePath)) return false;
        _ffplay = ffplay;

        // ffplay is not DPI aware: its sizes are in units of 96 DPI.
        double scale = 1;
        try
        {
            using var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero);
            scale = g.DpiX / 96.0;
        }
        catch { }

        var screen = System.Windows.Forms.Screen.PrimaryScreen;
        int left, top, width, height;
        bool fullScreen = false;
        if (place is { } p)
        {
            left = p.Left;
            top = p.Top;
            width = p.Width;
            height = p.Height;
            fullScreen = width >= screen.Bounds.Width && height >= screen.Bounds.Height;
        }
        else
        {
            // A window of 80 % of the screen, the teacher's proportions, in the middle.
            var area = screen.WorkingArea;
            double ratio = _recording.TeacherWidth > 0 && _recording.TeacherHeight > 0
                ? (double)_recording.TeacherWidth / _recording.TeacherHeight : 16.0 / 9;
            width = (int)(area.Width * 0.8);
            height = (int)(width / ratio);
            if (height > area.Height * 0.8)
            {
                height = (int)(area.Height * 0.8);
                width = (int)(height * ratio);
            }
            left = area.Left + (area.Width - width) / 2;
            top = area.Top + (area.Height - height) / 2;
        }

        string N(double v) => ((int)Math.Round(v / scale)).ToString(CultureInfo.InvariantCulture);
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-stats", "-sync", "video", "-an", "-autoexit",
            // Seek by time, not by bytes (ffplay's default for MPEG-TS lands far from the 10 s asked).
            "-bytes", "0",
            "-window_title", Title, "-left", N(left), "-top", N(top), "-x", N(width), "-y", N(height),
        };
        if (fullScreen) args.Add("-fs");
        if (at > 0.5) args.AddRange(new[] { "-ss", at.ToString("0.##", CultureInfo.InvariantCulture) });
        args.AddRange(new[] { "-i", ShareRecorder.FilePath });

        var psi = new ProcessStartInfo(ffplay, ProcessArgs.Join(args))
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        try
        {
            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.Exited += (_, _) => _ui.BeginInvoke(new Action(() => Ended(proc)));
            proc.Start();
            _proc = proc;
            var reader = new Thread(() => ReadClock(proc)) { IsBackground = true, Name = "replay clock" };
            reader.Start();
        }
        catch (Exception ex)
        {
            Log.Error("Replay player could not start", ex);
            _proc = null;
            return false;
        }

        _window = IntPtr.Zero;
        _shown = null;
        _videoTime = double.NaN;
        _follow.Start();
        Log.Info(at > 0.5 ? $"Replay of the share opened at {at:0} s" : "Replay of the share opened");
        return true;
    }

    public void Close()
    {
        var proc = _proc;
        _proc = null;
        StopLayers();
        Kill(proc);
    }

    static void Kill(Process? proc)
    {
        if (proc is null) return;
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill();
                proc.WaitForExit(2000); // the file can be deleted afterwards
            }
        }
        catch { }
    }

    void Ended(Process proc)
    {
        if (_proc != proc) return; // closed on purpose, or restarted elsewhere in the video
        _proc = null;
        StopLayers();
        Log.Info("Replay of the share closed");
        Closed?.Invoke();
    }

    void StopLayers()
    {
        _follow.Stop();
        _overlay?.End();
        _overlay?.Close();
        _overlay = null;
        _controls?.Close();
        _controls = null;
        _window = IntPtr.Zero;
    }

    // ---------------------------------------------------------------- the bar's buttons

    /// <summary>ffplay's own keys, posted to its window (the arrows seek 10 s, Space pauses).</summary>
    void Key(int vk, int scanCode, bool extended)
    {
        if (_window == IntPtr.Zero) return;
        int l = 1 | (scanCode << 16) | (extended ? 1 << 24 : 0);
        Native.PostMessage(_window, WM_KEYDOWN, new IntPtr(vk), new IntPtr(l));
        // Bits 30-31 set (key up): built as an int, so it also fits a 32-bit IntPtr.
        Native.PostMessage(_window, WM_KEYUP, new IntPtr(vk), new IntPtr(unchecked(l | (int)0xC0000000)));
    }

    void Skip(int direction)
    {
        const int VK_LEFT = 0x25, VK_RIGHT = 0x27;
        if (direction < 0) Key(VK_LEFT, 0x4B, true);
        else Key(VK_RIGHT, 0x4D, true);
    }

    void Pause()
    {
        const int VK_SPACE = 0x20;
        Key(VK_SPACE, 0x39, false);
    }

    /// <summary>ffplay started again at that point, at the same place and size.</summary>
    void Seek(double fraction)
    {
        if (_ffplay is null || _window == IntPtr.Zero) return;
        Native.RECT? place = null;
        if (Native.GetClientRect(_window, out var client))
        {
            var origin = new Native.POINT();
            if (Native.ClientToScreen(_window, ref origin))
                place = new Native.RECT { Left = origin.X, Top = origin.Y, Right = origin.X + client.Width, Bottom = origin.Y + client.Height };
        }
        var old = _proc;
        _proc = null; // its end is not the student closing it
        StopLayers();
        Kill(old);
        if (!Start(_ffplay, fraction * _recording.Duration, place)) Closed?.Invoke();
    }

    // ---------------------------------------------------------------- clock and pointer

    /// <summary>ffplay's status line: "  12.34 M-V: ..." every ~30 ms, ended by a carriage return.</summary>
    void ReadClock(Process proc)
    {
        try
        {
            var stream = proc.StandardError.BaseStream;
            var line = new StringBuilder();
            int b;
            while ((b = stream.ReadByte()) >= 0)
            {
                if (b != '\r' && b != '\n')
                {
                    if (line.Length < 200) line.Append((char)b);
                    continue;
                }
                var text = line.ToString().Trim();
                line.Clear();
                int space = text.IndexOf(' ');
                if (space > 0 && text.IndexOf("-V:", StringComparison.Ordinal) > 0
                    && double.TryParse(text.Substring(0, space), NumberStyles.Float, CultureInfo.InvariantCulture, out var time))
                {
                    if (_proc != proc) continue;
                    _videoTime = time;
                    if (Interlocked.Exchange(ref _clockQueued, 1) == 0)
                        _ui.BeginInvoke(DispatcherPriority.Render, new Action(OnClock));
                }
                else if (text.Length > 0 && text[0] != '\x1b' && text.IndexOf("fd=", StringComparison.Ordinal) < 0)
                    Log.Info("Replay: " + text); // an error (not a status line, nor its terminal codes)
            }
        }
        catch { }
    }

    void OnClock()
    {
        Interlocked.Exchange(ref _clockQueued, 0);
        if (double.IsNaN(_videoTime)) return;
        _controls?.Update(_recording.PositionOf(_videoTime), _recording.Duration);
        if (_overlay is null) return;
        var p = _recording.CursorAt(_videoTime);
        if (p is null || ReferenceEquals(p, _shown)) return;
        _shown = p;
        _overlay.Update(p);
    }

    /// <summary>Keeps the bar and the pointer layer on the player's video area (moved, resized, full screen).</summary>
    void Follow()
    {
        if (_proc is not { HasExited: false } proc) return;
        if (_window == IntPtr.Zero || !Native.IsWindow(_window))
        {
            _window = Native.GetAppWindows().FirstOrDefault(w => w.Pid == proc.Id).Hwnd;
            if (_window == IntPtr.Zero) return;
            StopLayersKeepTimer();
            // Owned by the player: above it, never above the other programs, hidden with it when minimized.
            if (_recording.SeparateCursor)
            {
                _overlay = new ShareCursorOverlay(topmost: false);
                foreach (var shape in _recording.Shapes) _overlay.AddShape(shape);
                new WindowInteropHelper(_overlay).Owner = _window;
                _overlay.Begin(_recording.TeacherWidth, _recording.TeacherHeight);
                _shown = null;
            }
            _controls = new ReplayControls();
            _controls.SkipRequested += Skip;
            _controls.PauseRequested += Pause;
            _controls.SeekRequested += Seek;
            new WindowInteropHelper(_controls).Owner = _window;
            _controls.Show();
        }
        if (Native.IsIconic(_window)) return;
        if (!Native.GetClientRect(_window, out var client)) return;
        var origin = new Native.POINT();
        if (!Native.ClientToScreen(_window, ref origin)) return;
        var source = (System.Windows.Media.Visual?)_controls ?? _overlay;
        var toDip = source is null ? System.Windows.Media.Matrix.Identity
            : PresentationSource.FromVisual(source)?.CompositionTarget?.TransformFromDevice ?? System.Windows.Media.Matrix.Identity;
        var topLeft = toDip.Transform(new Point(origin.X, origin.Y));
        var size = toDip.Transform(new Point(client.Width, client.Height));
        var area = new Rect(topLeft.X, topLeft.Y, size.X, size.Y);
        _overlay?.SetArea(area);
        if (_controls is { } c)
        {
            double top = area.Bottom - ReplayControls.BarHeight;
            if (c.Left != area.Left) c.Left = area.Left;
            if (c.Top != top) c.Top = top;
            if (c.Width != area.Width) c.Width = area.Width;
            if (c.Height != ReplayControls.BarHeight) c.Height = ReplayControls.BarHeight;
        }
    }

    void StopLayersKeepTimer()
    {
        _overlay?.End();
        _overlay?.Close();
        _overlay = null;
        _controls?.Close();
        _controls = null;
    }
}
