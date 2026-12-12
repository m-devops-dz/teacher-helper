using System.Runtime.InteropServices;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// Remote control: replays the teacher's mouse and keyboard on this PC with SendInput. Keys are sent by scan code,
/// so they type what the student's keyboard layout (Arabic, French...) gives for that key. The agent is not elevated:
/// Windows does not let it drive UAC prompts, elevated programs or the Ctrl+Alt+Del screen.
/// </summary>
static class InputInjector
{
    const int InputMouse = 0, InputKeyboard = 1;
    const uint MouseMove = 0x0001, MouseAbsolute = 0x8000, MouseWheel = 0x0800;
    const uint LeftDown = 0x0002, LeftUp = 0x0004, RightDown = 0x0008, RightUp = 0x0010, MiddleDown = 0x0020, MiddleUp = 0x0040;
    const uint KeyExtended = 0x0001, KeyUpFlag = 0x0002, KeyScanCode = 0x0008;
    static readonly TimeSpan ReportEvery = TimeSpan.FromSeconds(5);
    static DateTime _lastReport = DateTime.MinValue;

    /// <summary>Why Windows ignored the teacher's input (told to the teacher, at most every 5 seconds).</summary>
    public static event Action<string>? Refused;

    /// <summary><paramref name="checkForeground"/>: false in the SYSTEM helper, which administrator windows obey.</summary>
    public static void Apply(InputPayload p, bool checkForeground = true)
    {
        // Windows drops input aimed at an administrator's window without any error (UIPI): say so for clicks and keys.
        if (checkForeground && p.Kind is InputKind.Down or InputKind.Key && ForegroundIsProtected())
            Report(L.T("نافذة بصلاحيات المسؤول في المقدمة عند التلميذ: لا يمكن التحكم بها (أغلقها من حاسوب التلميذ)"));
        switch (p.Kind)
        {
            case InputKind.Move:
                Mouse(p, MouseMove);
                break;
            case InputKind.Down:
                Mouse(p, MouseMove | ButtonFlag(p.Button, down: true));
                break;
            case InputKind.Up:
                Mouse(p, MouseMove | ButtonFlag(p.Button, down: false));
                break;
            case InputKind.Wheel:
                Send(new Input { Type = InputMouse, Mouse = new MouseInput { Data = p.Delta, Flags = MouseWheel } });
                break;
            case InputKind.Key:
                if (p.ScanCode <= 0 || p.ScanCode > 0xFF) return;
                uint flags = KeyScanCode | (p.Extended ? KeyExtended : 0) | (p.KeyUp ? KeyUpFlag : 0);
                Send(new Input { Type = InputKeyboard, Keyboard = new KeyboardInput { Scan = (ushort)p.ScanCode, Flags = flags } });
                break;
        }
    }

    static uint ButtonFlag(string button, bool down) => button switch
    {
        PointerButton.Right => down ? RightDown : RightUp,
        "middle" => down ? MiddleDown : MiddleUp,
        _ => down ? LeftDown : LeftUp,
    };

    /// <summary>Absolute coordinates 0–65535 map onto the primary screen.</summary>
    static void Mouse(InputPayload p, uint flags)
    {
        int x = (int)Math.Round(Math.Max(0, Math.Min(1, p.X)) * 65535);
        int y = (int)Math.Round(Math.Max(0, Math.Min(1, p.Y)) * 65535);
        Send(new Input { Type = InputMouse, Mouse = new MouseInput { X = x, Y = y, Flags = flags | MouseAbsolute } });
    }

    static void Send(Input input)
    {
        var inputs = new[] { input };
        if (SendInput(1, inputs, Marshal.SizeOf(typeof(Input))) != 1)
        {
            int error = Marshal.GetLastWin32Error();
            Log.Info($"SendInput refused (error {error}): an elevated window or the secure desktop is in front");
            Report(L.T("رفض Windows الإدخال (الخطأ {0}): شاشة محمية أو نافذة بصلاحيات المسؤول في المقدمة", error));
        }
    }

    static void Report(string message)
    {
        if (DateTime.Now - _lastReport < ReportEvery) return;
        _lastReport = DateTime.Now;
        Log.Info("Control: " + message);
        Refused?.Invoke(message);
    }

    /// <summary>
    /// The window in front belongs to an elevated program (or another account): its token cannot even be opened from
    /// this non-elevated agent, or says "elevated".
    /// </summary>
    static bool ForegroundIsProtected()
    {
        var hwnd = Native.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return false;
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || pid == (uint)System.Diagnostics.Process.GetCurrentProcess().Id) return false;
        var process = OpenProcess(ProcessQueryLimited, false, pid);
        if (process == IntPtr.Zero) return false;
        try
        {
            if (!OpenProcessToken(process, TokenQuery, out var token)) return Marshal.GetLastWin32Error() == 5; // access denied
            try
            {
                return GetTokenInformation(token, TokenElevation, out int elevated, 4, out _) && elevated != 0;
            }
            finally
            {
                CloseHandle(token);
            }
        }
        finally
        {
            CloseHandle(process);
        }
    }

    const uint ProcessQueryLimited = 0x1000, TokenQuery = 0x0008;
    const int TokenElevation = 20;

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returned);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);

    // INPUT: a 4-byte type, then the union aligned to a pointer (offset 8 and 40 bytes in a 64-bit process,
    // offset 4 and 28 bytes in a 32-bit one); sequential layout gets both right.
    [StructLayout(LayoutKind.Sequential)]
    struct Input
    {
        public int Type;
        InputUnion _union;
        public MouseInput Mouse { set => _union.Mouse = value; }
        public KeyboardInput Keyboard { set => _union.Keyboard = value; }
    }

    [StructLayout(LayoutKind.Explicit)]
    struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MouseInput
    {
        public int X;
        public int Y;
        public int Data;
        public uint Flags;
        public uint Time;
        public IntPtr Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct KeyboardInput
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public IntPtr Extra;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint count, Input[] inputs, int size);
}
