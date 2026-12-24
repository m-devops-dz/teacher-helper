using System.Runtime.InteropServices;
using System.Text;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>Keys pressed together, as virtual-key codes: the modifiers (left/right codes) and the other key (0: none).</summary>
sealed class KeyCombo
{
    public readonly List<int> Modifiers;
    public readonly int Key;

    /// <summary>Layout of the program the teacher types in.</summary>
    public readonly IntPtr Layout;

    /// <summary>What the key writes there (+, a, A, ض...); null: a shortcut or a key that writes nothing.</summary>
    public readonly string? Text;

    /// <summary>Caps Lock and Num Lock are on.</summary>
    public readonly bool Caps, Num;

    public KeyCombo(List<int> modifiers, int key, IntPtr layout, bool caps = false, bool num = false)
    {
        Modifiers = modifiers;
        Key = key;
        Layout = layout;
        Caps = caps;
        Num = num;
        bool altGr = modifiers.Contains(KeyWatcher.RAlt);
        bool shortcut = modifiers.Any(m => m is KeyWatcher.LWin or KeyWatcher.RWin or KeyWatcher.LAlt)
                        || (!altGr && modifiers.Any(m => m is KeyWatcher.LCtrl or KeyWatcher.RCtrl));
        if (key != 0 && !shortcut && KeyWatcher.IsCharacter(key))
            Text = KeyNames.Typed(key, layout, modifiers.Any(m => m is KeyWatcher.LShift or KeyWatcher.RShift), caps, altGr);
    }
}

/// <summary>
/// Reads the shortcuts the teacher presses while sharing, for <see cref="KeyOverlay"/>. The key states are read 33 times
/// a second, as for the mouse buttons (<see cref="CursorCaster"/>): a global keyboard hook would delay typing on a
/// busy PC and antivirus programs flag it. Nothing is stored or logged.
/// Typed text is reported only if the teacher wants it, and not in a password box (<see cref="PasswordBoxes"/>).
/// </summary>
sealed class KeyWatcher
{
    public const int Back = 0x08, Tab = 0x09, Enter = 0x0D, Caps = 0x14, Esc = 0x1B, Space = 0x20, PageUp = 0x21, PageDown = 0x22,
        End = 0x23, Home = 0x24, Left = 0x25, Up = 0x26, Right = 0x27, Down = 0x28, PrintScreen = 0x2C, Insert = 0x2D,
        Delete = 0x2E, LWin = 0x5B, RWin = 0x5C, Menu = 0x5D, NumLock = 0x90, F1 = 0x70, F12 = 0x7B,
        LShift = 0xA0, RShift = 0xA1, LCtrl = 0xA2, RCtrl = 0xA3, LAlt = 0xA4, RAlt = 0xA5;

    const int IntervalMs = 30;

    /// <summary>Ctrl, Alt or Shift alone is shown only when held (Ctrl + click...), not at each passing press.</summary>
    static readonly TimeSpan HoldAlone = TimeSpan.FromMilliseconds(300);

    /// <summary>In the order they are written: Win + Ctrl + Alt + Shift.</summary>
    static readonly int[] ModifierKeys = { LWin, RWin, LCtrl, RCtrl, LAlt, RAlt, LShift, RShift };

    static readonly int[] Special = new[] { Tab, Caps, Esc, PageUp, PageDown, End, Home, PrintScreen, Insert, Delete, Menu, NumLock }
        .Concat(Enumerable.Range(F1, F12 - F1 + 1)).ToArray();

    /// <summary>Pressed all the time while typing: shown only with a modifier.</summary>
    static readonly int[] Editing = { Back, Enter, Space, Left, Up, Right, Down };

    /// <summary>Digits, letters, number pad and punctuation.</summary>
    static readonly int[] Characters = Enumerable.Range(0x30, 10).Concat(Enumerable.Range(0x41, 26))
        .Concat(Enumerable.Range(0x60, 16)).Concat(Enumerable.Range(0xBA, 7)).Concat(Enumerable.Range(0xDB, 5))
        .Concat(new[] { 0xE2 }).ToArray();

    public static bool IsCharacter(int vk) => Characters.Contains(vk);

    static readonly int[] OtherKeys = Special.Concat(Editing).Concat(Characters).ToArray();

    readonly Func<bool> _enabled, _typing;
    volatile Thread? _thread;

    /// <param name="enabled">The teacher's choice, read each time: false = the keyboard is not read at all.</param>
    /// <param name="typing">True: every key; false: shortcuts and special keys only.</param>
    public KeyWatcher(Func<bool> enabled, Func<bool> typing)
    {
        _enabled = enabled;
        _typing = typing;
    }

    /// <summary>Raised on a worker thread: a shortcut was pressed; every key was released.</summary>
    public event Action<KeyCombo>? Pressed;
    public event Action? Released;

    public void Start()
    {
        if (_thread is not null) return;
        _thread = new Thread(Loop) { IsBackground = true, Name = "KeyWatcher" };
        _thread.Start();
    }

    public void Stop() => _thread = null;

    void Loop()
    {
        var down = new HashSet<int>();
        bool primed = false, shown = false;
        DateTime? aloneSince = null;
        var window = IntPtr.Zero;
        while (_thread == Thread.CurrentThread)
        {
            Thread.Sleep(IntervalMs);
            if (!_enabled())
            {
                primed = false;
                continue;
            }
            try
            {
                bool typing = _typing();
                if (typing && Native.GetForegroundWindow() is var now && now != window)
                {
                    window = now;
                    PasswordBoxes.Prepare();
                }
                var fresh = new List<int>();
                foreach (var vk in ModifierKeys.Concat(OtherKeys))
                {
                    int state = Native.GetAsyncKeyState(vk);
                    bool held = (state & 0x8000) != 0;
                    // Low bit: pressed since the last read, so a tap between two reads is not lost.
                    bool tapped = (state & 1) != 0;
                    if ((held || tapped) && !down.Contains(vk)) fresh.Add(vk);
                    if (held) down.Add(vk);
                    else down.Remove(vk);
                }
                if (!primed) // presses from before the start
                {
                    primed = true;
                    shown = false;
                    aloneSince = null;
                    continue;
                }

                var modifiers = ModifierKeys.Where(vk => down.Contains(vk) || fresh.Contains(vk)).ToList();
                KeyCombo? combo = null;
                int key = fresh.LastOrDefault(vk => !ModifierKeys.Contains(vk));
                if (key != 0)
                {
                    aloneSince = null;
                    if (IsShown(modifiers, key) || (typing && !(Writes(key) && PasswordBoxes.HasFocus())))
                        combo = Combo(modifiers, key);
                }
                else if (fresh.Count > 0)
                {
                    // AltGr (right Alt, with a Ctrl added by Windows) types characters.
                    if (modifiers.Contains(RAlt)) aloneSince = null;
                    else if (modifiers.Count > 1 || IsWin(modifiers[0])) combo = Combo(modifiers, 0);
                    else aloneSince = DateTime.UtcNow;
                }
                else if (aloneSince is { } since && modifiers.Count == 1 && DateTime.UtcNow - since > HoldAlone)
                {
                    aloneSince = null;
                    if (typing || modifiers[0] is LCtrl or RCtrl or LAlt) combo = Combo(modifiers, 0);
                }

                if (combo is not null)
                {
                    aloneSince = null;
                    shown = true;
                    Pressed?.Invoke(combo);
                }
                if (down.Count == 0)
                {
                    aloneSince = null;
                    if (shown) Released?.Invoke();
                    shown = false;
                }
            }
            catch (Exception ex)
            {
                Log.Error("Reading the keyboard failed", ex);
                Thread.Sleep(1000);
            }
        }
    }

    static KeyCombo Combo(List<int> modifiers, int key) => new(modifiers, key, KeyNames.CurrentLayout(),
        (GetKeyState(Caps) & 1) != 0, (GetKeyState(NumLock) & 1) != 0);

    [DllImport("user32.dll")]
    static extern short GetKeyState(int vk);

    /// <summary>Keys that would tell a password, or its length.</summary>
    static bool Writes(int key) => IsCharacter(key) || key is Space or Back;

    static bool IsWin(int vk) => vk is LWin or RWin;

    /// <summary>
    /// Shown even when typed text is not. Keys that write something are shown only in a shortcut: never alone or with Shift, nor with AltGr or Ctrl + Alt
    /// (@, #, €...), nor Alt + number pad (character codes).
    /// </summary>
    internal static bool IsShown(List<int> modifiers, int key)
    {
        if (Special.Contains(key)) return true;
        bool ctrl = modifiers.Contains(LCtrl) || modifiers.Contains(RCtrl);
        bool alt = modifiers.Contains(LAlt) || modifiers.Contains(RAlt);
        bool win = modifiers.Any(IsWin);
        if (Editing.Contains(key))
            return ctrl || alt || win || (modifiers.Count > 0 && key is not (Back or Space));
        if (modifiers.Contains(RAlt) || (ctrl && alt)) return false;
        if (alt && key is >= 0x60 and <= 0x6F) return false;
        return ctrl || alt || win;
    }
}

/// <summary>The names written on the keys, and where a key is on the keyboard, for the teacher's keyboard layout.</summary>
static class KeyNames
{
    /// <summary>Languages written in another alphabet: the keyboard picture uses another installed layout if there is one.</summary>
    static readonly int[] NonLatin = { 0x01, 0x02, 0x04, 0x08, 0x0D, 0x11, 0x12, 0x19, 0x1E, 0x20, 0x22, 0x23, 0x29, 0x2A, 0x2B,
        0x2F, 0x37, 0x39, 0x3F, 0x45, 0x50, 0x59, 0x60, 0x63, 0x80, 0x8C, 0x92 };

    /// <summary>The layout of the program the teacher is typing in.</summary>
    public static IntPtr CurrentLayout() => GetKeyboardLayout(Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out _));

    /// <summary>The layout printed on the picture: the current one, or a Latin one when it is Arabic, Russian...</summary>
    public static IntPtr PictureLayout(IntPtr current)
    {
        if (IsLatin(current)) return current;
        var all = new IntPtr[32];
        int count = GetKeyboardLayoutList(all.Length, all);
        var latin = all.Take(count).FirstOrDefault(IsLatin);
        return latin != IntPtr.Zero ? latin : current;
    }

    static int Language(IntPtr layout) => (int)(layout.ToInt64() & 0x3FF);
    public static bool IsLatin(IntPtr layout) => layout != IntPtr.Zero && !NonLatin.Contains(Language(layout));

    /// <summary>European keyboards have one more key, beside the left Shift.</summary>
    public static bool HasExtraKey(IntPtr layout) => Language(layout) != 0x09;

    /// <summary>What each key writes with a layout: [vk, shift + 2 caps + 4 AltGr].</summary>
    static readonly Dictionary<IntPtr, string?[,]> Written = new();

    /// <summary>The text a key writes, null if nothing.</summary>
    public static string? Typed(int vk, IntPtr layout, bool shift, bool caps, bool altGr)
    {
        string?[,] table;
        lock (Written)
            if (!Written.TryGetValue(layout, out table)) Written[layout] = table = ReadLayout(layout);
        return table[vk, (shift ? 1 : 0) + (caps ? 2 : 0) + (altGr ? 4 : 0)];
    }

    /// <summary>
    /// Read once per layout, not at each key: before Windows 10 1607, ToUnicodeEx also swallows the accent (^, ¨) that
    /// the teacher may be typing.
    /// </summary>
    static string?[,] ReadLayout(IntPtr layout)
    {
        var table = new string?[256, 8];
        var text = new StringBuilder(8);
        for (int vk = 0x30; vk < 0xE3; vk++)
        {
            if (!KeyWatcher.IsCharacter(vk)) continue;
            uint scanCode = (uint)ScanCode(vk, layout);
            for (int i = 0; i < 8; i++)
            {
                var state = new byte[256];
                if ((i & 1) != 0) state[0x10] = 0x80;
                if ((i & 2) != 0) state[KeyWatcher.Caps] = 1;
                if ((i & 4) != 0) state[0x11] = state[0x12] = 0x80;
                text.Clear();
                int count = ToUnicodeEx((uint)vk, scanCode, state, text, text.Capacity, 4, layout);
                var written = count == 0 || text.Length == 0 ? "" : text.ToString(0, count < 0 ? 1 : Math.Min(count, text.Length));
                if (written.Length > 0 && !char.IsControl(written[0]) && written[0] != ' ') table[vk, i] = written;
                if (count < 0) // an accent waiting for its letter: finish it
                    ToUnicodeEx(KeyWatcher.Space, 0x39, new byte[256], text, text.Capacity, 4, layout);
            }
        }
        return table;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int ToUnicodeEx(uint vk, uint scanCode, byte[] state, StringBuilder text, int size, uint flags, IntPtr layout);

    public static int ScanCode(int vk, IntPtr layout) => (int)MapVirtualKeyEx((uint)vk, 0, layout);
    public static int KeyAt(int scanCode, IntPtr layout) => (int)MapVirtualKeyEx((uint)scanCode, 1, layout);

    public static string Of(int vk, IntPtr layout)
    {
        switch (vk)
        {
            case KeyWatcher.Back: return "Backspace";
            case KeyWatcher.Tab: return "Tab";
            case KeyWatcher.Enter: return "Enter";
            case KeyWatcher.Caps: return "Caps Lock";
            case KeyWatcher.Esc: return "Esc";
            case KeyWatcher.Space: return "Space";
            case KeyWatcher.PageUp: return "Page Up";
            case KeyWatcher.PageDown: return "Page Down";
            case KeyWatcher.End: return "End";
            case KeyWatcher.Home: return "Home";
            case KeyWatcher.Left: return "←";
            case KeyWatcher.Up: return "↑";
            case KeyWatcher.Right: return "→";
            case KeyWatcher.Down: return "↓";
            case KeyWatcher.PrintScreen: return "Print Screen";
            case KeyWatcher.Insert: return "Insert";
            case KeyWatcher.Delete: return "Delete";
            case KeyWatcher.Menu: return "Menu";
            case KeyWatcher.NumLock: return "Num Lock";
            case KeyWatcher.LWin: case KeyWatcher.RWin: return "Win";
            case KeyWatcher.LCtrl: case KeyWatcher.RCtrl: return "Ctrl";
            case KeyWatcher.LAlt: case KeyWatcher.RAlt: return "Alt";
            case KeyWatcher.LShift: case KeyWatcher.RShift: return "Shift";
        }
        if (vk is >= KeyWatcher.F1 and <= KeyWatcher.F12) return "F" + (vk - KeyWatcher.F1 + 1);
        if (vk is (>= 0x30 and <= 0x39) or (>= 0x41 and <= 0x5A)) return ((char)vk).ToString();
        if (vk is >= 0x60 and <= 0x69) return ((char)('0' + vk - 0x60)).ToString();
        // The high bit marks a dead key (^, ¨).
        var c = (char)(MapVirtualKeyEx((uint)vk, 2, layout) & 0x7FFF);
        if (c > ' ' && c < 0x250) return char.ToUpperInvariant(c).ToString();
        return vk switch // Arabic, Russian... letter on this key: the sign of the US keyboard
        {
            0xBA => ";", 0xBB => "=", 0xBC => ",", 0xBD => "-", 0xBE => ".", 0xBF => "/", 0xC0 => "`",
            0xDB => "[", 0xDC => "\\", 0xDD => "]", 0xDE => "'", 0xE2 => "<",
            0x6A => "*", 0x6B => "+", 0x6D => "-", 0x6E => ".", 0x6F => "/",
            _ => "",
        };
    }

    [DllImport("user32.dll")]
    static extern IntPtr GetKeyboardLayout(uint thread);

    [DllImport("user32.dll")]
    static extern int GetKeyboardLayoutList(int count, [Out] IntPtr[] list);

    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyExW")]
    static extern uint MapVirtualKeyEx(uint code, uint mapType, IntPtr layout);
}
