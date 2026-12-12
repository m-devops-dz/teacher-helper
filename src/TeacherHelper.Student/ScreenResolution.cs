using System.Drawing;
using System.Runtime.InteropServices;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// Screen resolution of this session's primary screen, set by the teacher (the "screen resolution" add-on). A standard
/// user may change it, so no elevation is needed. The mode asked for is matched to the nearest one the screen supports;
/// 0×0 is the screen's native (largest) mode. Saved in Windows like a change made in the display settings, so it stays
/// after a restart and after uninstalling.
/// </summary>
static class ScreenResolution
{
    const int ENUM_CURRENT_SETTINGS = -1;
    const int DM_BITSPERPEL = 0x40000, DM_PELSWIDTH = 0x80000, DM_PELSHEIGHT = 0x100000, DM_DISPLAYFREQUENCY = 0x400000;
    const int CDS_UPDATEREGISTRY = 0x1;
    const int DISP_CHANGE_SUCCESSFUL = 0, DISP_CHANGE_RESTART = 1;

    public static Size Current
    {
        get
        {
            var dm = NewMode();
            return EnumDisplaySettings(null, ENUM_CURRENT_SETTINGS, ref dm) ? new Size(dm.dmPelsWidth, dm.dmPelsHeight) : Size.Empty;
        }
    }

    /// <summary>The mode that would be used for <paramref name="width"/>×<paramref name="height"/> (0×0: native).</summary>
    public static Size? Resolve(int width, int height) =>
        Pick(width, height) is { } m ? new Size(m.dmPelsWidth, m.dmPelsHeight) : null;

    /// <summary>Returns null when done, or the reason it could not be done (in Arabic, for the teacher).</summary>
    public static string? Apply(int width, int height)
    {
        var mode = Pick(width, height);
        if (mode is not { } dm) return L.T("لا توجد دقة مناسبة لهذه الشاشة");
        var current = NewMode();
        if (EnumDisplaySettings(null, ENUM_CURRENT_SETTINGS, ref current) &&
            current.dmPelsWidth == dm.dmPelsWidth && current.dmPelsHeight == dm.dmPelsHeight)
            return null;
        dm.dmFields = DM_PELSWIDTH | DM_PELSHEIGHT | DM_BITSPERPEL | DM_DISPLAYFREQUENCY;
        int r = ChangeDisplaySettingsEx(null, ref dm, IntPtr.Zero, CDS_UPDATEREGISTRY, IntPtr.Zero);
        Log.Info($"Screen resolution {dm.dmPelsWidth}x{dm.dmPelsHeight} @{dm.dmDisplayFrequency} Hz (asked {width}x{height}): result {r}");
        return r switch
        {
            DISP_CHANGE_SUCCESSFUL => null,
            DISP_CHANGE_RESTART => L.T("تُطبَّق الدقة بعد إعادة تشغيل الحاسوب"),
            _ => L.T("رفض ويندوز تغيير الدقة (الخطأ {0})", r),
        };
    }

    /// <summary>
    /// Every mode of the screen at its highest colour depth; then the exact size, or else the closest one (not larger
    /// when possible, so nothing ends up off screen). The refresh rate in use is kept when the mode has it, else 60 Hz,
    /// else the highest.
    /// </summary>
    static DEVMODE? Pick(int width, int height)
    {
        var modes = new List<DEVMODE>();
        for (int i = 0; ; i++)
        {
            var dm = NewMode();
            if (!EnumDisplaySettings(null, i, ref dm)) break;
            if (dm.dmPelsWidth >= 640 && dm.dmPelsHeight >= 480) modes.Add(dm);
        }
        if (modes.Count == 0) return null;
        int bpp = modes.Max(m => m.dmBitsPerPel);
        modes = modes.Where(m => m.dmBitsPerPel == bpp).ToList();

        IEnumerable<DEVMODE> sized;
        if ((width <= 0 || height <= 0) && NativeSize() is { } native)
        {
            width = native.Width;
            height = native.Height;
        }
        if (width <= 0 || height <= 0)
        {
            // Monitor unknown: the largest mode (may be a virtual "super resolution" mode on some graphics cards).
            int area = modes.Max(m => m.dmPelsWidth * m.dmPelsHeight);
            sized = modes.Where(m => m.dmPelsWidth * m.dmPelsHeight == area);
        }
        else
        {
            var fits = modes.Where(m => m.dmPelsWidth <= width && m.dmPelsHeight <= height).ToList();
            var pool = fits.Count > 0 ? fits : modes;
            var best = pool.OrderBy(m => Math.Abs(m.dmPelsWidth - width) + Math.Abs(m.dmPelsHeight - height)).First();
            sized = pool.Where(m => m.dmPelsWidth == best.dmPelsWidth && m.dmPelsHeight == best.dmPelsHeight);
        }

        var current = NewMode();
        int hz = EnumDisplaySettings(null, ENUM_CURRENT_SETTINGS, ref current) ? current.dmDisplayFrequency : 60;
        var list = sized.ToList();
        return list.FirstOrDefault(m => m.dmDisplayFrequency == hz) is { dmSize: > 0 } same ? same
             : list.FirstOrDefault(m => m.dmDisplayFrequency == 60) is { dmSize: > 0 } sixty ? sixty
             : list.OrderByDescending(m => m.dmDisplayFrequency).First();
    }

    const int QDC_ONLY_ACTIVE_PATHS = 2;
    const int GET_SOURCE_NAME = 1, GET_TARGET_PREFERRED_MODE = 3;
    const int PathSize = 72, ModeSize = 64;

    /// <summary>
    /// The primary monitor's preferred (native) resolution, as Windows reads it from the monitor. The largest mode in
    /// the list is not it: AMD / NVIDIA list larger virtual modes (3840×2160 on a 1920×1080 screen). Null when unknown
    /// (remote session, old driver).
    /// </summary>
    public static Size? NativeSize()
    {
        try
        {
            var primary = System.Windows.Forms.Screen.PrimaryScreen?.DeviceName;
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out int nPaths, out int nModes) != 0 || nPaths == 0) return null;
            var paths = Marshal.AllocHGlobal(nPaths * PathSize);
            var modes = Marshal.AllocHGlobal(Math.Max(1, nModes) * ModeSize);
            try
            {
                if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref nPaths, paths, ref nModes, modes, IntPtr.Zero) != 0) return null;
                Size? first = null;
                for (int i = 0; i < nPaths; i++)
                {
                    var path = paths + i * PathSize;
                    // sourceInfo: adapter LUID (8), id; targetInfo at 20: adapter LUID (8), id.
                    var source = Info(GET_SOURCE_NAME, 20 + 64, Marshal.ReadInt64(path), Marshal.ReadInt32(path + 8));
                    string? sourceName = null;
                    if (source != IntPtr.Zero)
                    {
                        sourceName = Marshal.PtrToStringUni(source + 20);
                        Marshal.FreeHGlobal(source);
                    }
                    var preferred = Info(GET_TARGET_PREFERRED_MODE, 80, Marshal.ReadInt64(path + 20), Marshal.ReadInt32(path + 28));
                    if (preferred == IntPtr.Zero) continue;
                    var size = new Size(Marshal.ReadInt32(preferred + 20), Marshal.ReadInt32(preferred + 24));
                    Marshal.FreeHGlobal(preferred);
                    if (size.Width <= 0 || size.Height <= 0) continue;
                    if (primary is not null && string.Equals(sourceName, primary, StringComparison.OrdinalIgnoreCase)) return size;
                    first ??= size;
                }
                return first;
            }
            finally
            {
                Marshal.FreeHGlobal(paths);
                Marshal.FreeHGlobal(modes);
            }
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            return null; // Windows Vista
        }
    }

    /// <summary>DisplayConfigGetDeviceInfo with a fresh packet (header: type, size, adapter LUID, id); freed by the caller.</summary>
    static IntPtr Info(int type, int size, long adapter, int id)
    {
        var p = Marshal.AllocHGlobal(size);
        for (int i = 0; i < size; i += 4) Marshal.WriteInt32(p + i, 0);
        Marshal.WriteInt32(p, type);
        Marshal.WriteInt32(p + 4, size);
        Marshal.WriteInt64(p + 8, adapter);
        Marshal.WriteInt32(p + 16, id);
        if (DisplayConfigGetDeviceInfo(p) == 0) return p;
        Marshal.FreeHGlobal(p);
        return IntPtr.Zero;
    }

    [DllImport("user32.dll")]
    static extern int GetDisplayConfigBufferSizes(int flags, out int numPaths, out int numModes);

    [DllImport("user32.dll")]
    static extern int QueryDisplayConfig(int flags, ref int numPaths, IntPtr paths, ref int numModes, IntPtr modes, IntPtr topologyId);

    [DllImport("user32.dll")]
    static extern int DisplayConfigGetDeviceInfo(IntPtr packet);

    static DEVMODE NewMode() => new() { dmSize = (short)Marshal.SizeOf(typeof(DEVMODE)), dmDeviceName = "", dmFormName = "" };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields;
        public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplaySettings(string? deviceName, int modeNum, ref DEVMODE devMode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int ChangeDisplaySettingsEx(string? deviceName, ref DEVMODE devMode, IntPtr hwnd, int flags, IntPtr param);
}
