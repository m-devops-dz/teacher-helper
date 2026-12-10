using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using TeacherHelper.Shared;
using Screen = System.Windows.Forms.Screen;

namespace TeacherHelper.Teacher;

/// <summary>
/// Follows the teacher's mouse while sharing, apart from the video: the video only moves 10–15 times a second and
/// arrives late, so a pointer drawn into it jerks. Here the position is read 30 times a second and sent on its own
/// (a few bytes, only when it moves); each student draws the pointer above the video. Each new pointer shape
/// (arrow, I-beam, hand...) is turned into a PNG once.
/// </summary>
sealed class CursorCaster
{
    const int IntervalMs = 33;
    /// <summary>Also sent when nothing moved, for PCs that joined since the last movement.</summary>
    static readonly TimeSpan Refresh = TimeSpan.FromSeconds(1);

    readonly object _gate = new();
    readonly Dictionary<IntPtr, CursorShapePayload> _shapesByHandle = new();
    readonly Dictionary<string, CursorShapePayload> _shapes = new();
    Thread? _thread;
    volatile bool _running;

    /// <summary>Raised on a worker thread when the pointer moved or changed shape, and every second.</summary>
    public event Action? Changed;

    /// <summary>The latest pointer state.</summary>
    public ShareCursorPayload Current { get; private set; } = new() { Visible = false };

    public CursorShapePayload? Shape(string id)
    {
        lock (_gate) return _shapes.TryGetValue(id, out var shape) ? shape : null;
    }

    public void Start()
    {
        if (_running) return;
        _running = true;
        _thread = new Thread(Loop) { IsBackground = true, Name = "CursorCaster" };
        _thread.Start();
    }

    public void Stop()
    {
        _running = false;
        _thread = null;
    }

    void Loop()
    {
        var lastRaise = DateTime.MinValue;
        while (_running)
        {
            try
            {
                var next = Read();
                var now = DateTime.UtcNow;
                if (!SameAs(next, Current) || now - lastRaise > Refresh)
                {
                    Current = next;
                    lastRaise = now;
                    Changed?.Invoke();
                }
            }
            catch (Exception ex)
            {
                Log.Error("Reading the mouse pointer failed", ex);
                Thread.Sleep(1000);
            }
            Thread.Sleep(IntervalMs);
        }
    }

    ShareCursorPayload Read()
    {
        var info = new CURSORINFO { cbSize = Marshal.SizeOf(typeof(CURSORINFO)) };
        if (!GetCursorInfo(ref info) || (info.flags & CURSOR_SHOWING) == 0 || info.hCursor == IntPtr.Zero)
            return new ShareCursorPayload { Visible = false };

        var screen = Screen.PrimaryScreen.Bounds; // the same area as the video (ScreenCaster)
        double x = (info.ptScreenPos.X - screen.X) / (double)screen.Width;
        double y = (info.ptScreenPos.Y - screen.Y) / (double)screen.Height;
        if (x < 0 || y < 0 || x >= 1 || y >= 1) return new ShareCursorPayload { Visible = false }; // on another monitor

        var shape = ShapeFor(info.hCursor);
        if (shape is null) return new ShareCursorPayload { Visible = false };
        // 4 decimals: a tenth of a pixel on a 4K screen, and short messages.
        return new ShareCursorPayload { X = Math.Round(x, 4), Y = Math.Round(y, 4), Shape = shape.Id, Button = PressedButton() };
    }

    /// <summary>A click is shown at least this long, so a quick one is still seen (and not lost between two reads).</summary>
    static readonly TimeSpan MinPressed = TimeSpan.FromMilliseconds(350);
    DateTime _leftUntil, _rightUntil;

    /// <summary>The teacher's choice (settings), read at each position: false = clicks are never sent.</summary>
    public Func<bool> ShowClicks { get; set; } = () => true;

    string PressedButton()
    {
        if (!ShowClicks()) return PointerButton.None;
        const int VK_LBUTTON = 0x01, VK_RBUTTON = 0x02;
        var now = DateTime.UtcNow;
        // GetAsyncKeyState reads the physical buttons: swap them back for a left-handed mouse.
        bool swapped = System.Windows.Forms.SystemInformation.MouseButtonsSwapped;
        if ((Native.GetAsyncKeyState(swapped ? VK_RBUTTON : VK_LBUTTON) & 0x8001) != 0) _leftUntil = now + MinPressed;
        if ((Native.GetAsyncKeyState(swapped ? VK_LBUTTON : VK_RBUTTON) & 0x8001) != 0) _rightUntil = now + MinPressed;
        return now < _leftUntil ? PointerButton.Left : now < _rightUntil ? PointerButton.Right : PointerButton.None;
    }

    static bool SameAs(ShareCursorPayload a, ShareCursorPayload b) =>
        a.Visible == b.Visible && (!a.Visible || (a.X == b.X && a.Y == b.Y && a.Shape == b.Shape && a.Button == b.Button));

    CursorShapePayload? ShapeFor(IntPtr handle)
    {
        lock (_gate)
            if (_shapesByHandle.TryGetValue(handle, out var known)) return known;

        var shape = Render(handle);
        if (shape is null) return null;
        lock (_gate)
        {
            if (_shapes.TryGetValue(shape.Id, out var same)) shape = same; // same picture, another handle
            else _shapes[shape.Id] = shape;
            _shapesByHandle[handle] = shape;
        }
        return shape;
    }

    /// <summary>
    /// Draws the pointer once on black and once on white: the difference gives the transparency, also for old
    /// black-and-white pointers. Pixels that invert the screen (the classic I-beam) become black with a white edge,
    /// so they show on any background.
    /// </summary>
    static CursorShapePayload? Render(IntPtr handle)
    {
        if (!GetIconInfo(handle, out var ii)) return null;
        int w, h;
        try
        {
            using var mask = Image.FromHbitmap(ii.hbmMask);
            w = mask.Width;
            h = ii.hbmColor == IntPtr.Zero ? mask.Height / 2 : mask.Height; // monochrome: AND and XOR masks stacked
        }
        finally
        {
            if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
            if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
        }
        if (w <= 0 || h <= 0 || w > 256 || h > 256) return null;

        var onBlack = Draw(handle, w, h, Color.Black);
        var onWhite = Draw(handle, w, h, Color.White);
        var argb = new int[w * h];
        var inverted = new bool[w * h];
        for (int i = 0; i < argb.Length; i++)
        {
            int b = onBlack[i], wh = onWhite[i];
            int br = (b >> 16) & 255, bg = (b >> 8) & 255, bb = b & 255;
            int wr = (wh >> 16) & 255, wg = (wh >> 8) & 255, wb = wh & 255;
            if (br > wr + 64 || bg > wg + 64 || bb > wb + 64)
            {
                inverted[i] = true;
                argb[i] = unchecked((int)0xFF000000);
                continue;
            }
            int alpha = 255 - Math.Max(wr - br, Math.Max(wg - bg, wb - bb));
            if (alpha <= 0) continue;
            // On black, the colour arrives multiplied by alpha: undo it.
            int r = Math.Min(255, br * 255 / alpha), g = Math.Min(255, bg * 255 / alpha), bl = Math.Min(255, bb * 255 / alpha);
            argb[i] = (alpha << 24) | (r << 16) | (g << 8) | bl;
        }
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                if (argb[i] != 0) continue;
                bool edge = (x > 0 && inverted[i - 1]) || (x < w - 1 && inverted[i + 1])
                         || (y > 0 && inverted[i - w]) || (y < h - 1 && inverted[i + w]);
                if (edge) argb[i] = unchecked((int)0xE0FFFFFF);
            }

        using var bitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < h; y++)
                Marshal.Copy(argb, y * w, data.Scan0 + y * data.Stride, w);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
        using var png = new MemoryStream();
        bitmap.Save(png, ImageFormat.Png);
        var bytes = png.ToArray();
        return new CursorShapePayload
        {
            Id = Crypto.Sha256Hex(bytes).Substring(0, 16),
            Png = Convert.ToBase64String(bytes),
            HotX = ii.xHotspot,
            HotY = ii.yHotspot,
        };
    }

    static int[] Draw(IntPtr handle, int w, int h, Color background)
    {
        using var bitmap = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(background);
            var hdc = g.GetHdc();
            try { DrawIconEx(hdc, 0, 0, handle, w, h, 0, IntPtr.Zero, DI_NORMAL); }
            finally { g.ReleaseHdc(hdc); }
        }
        var pixels = new int[w * h];
        var data = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            for (int y = 0; y < h; y++)
                Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * w, w);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
        return pixels;
    }

    // ------------------------------------------------------------------ Win32

    const int CURSOR_SHOWING = 0x1;
    const int DI_NORMAL = 0x3;

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct CURSORINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [DllImport("user32.dll")]
    static extern bool GetCursorInfo(ref CURSORINFO pci);

    [DllImport("user32.dll")]
    static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);

    [DllImport("user32.dll")]
    static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr hIcon, int cx, int cy, int step, IntPtr brush, int flags);

    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr hObject);
}
