using System.Runtime.InteropServices;
using Microsoft.Win32;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// While the screen is locked or the teacher's screen is shown: swallow every keystroke (Win, Alt+Tab, Alt+F4,
/// Ctrl+Esc, Ctrl+Shift+Esc...) and every mouse click (a double-click would take the viewer out of full screen).
/// Mouse movement stays allowed. Ctrl+Alt+Del cannot be blocked by any user-mode program.
/// </summary>
static class InputBlocker
{
    const int WM_MOUSEMOVE = 0x0200;
    const int VK_TAB = 0x09, VK_ESCAPE = 0x1B, VK_F4 = 0x73, VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_CONTROL = 0x11;
    const int LLKHF_ALTDOWN = 0x20;

    static readonly LowLevelHook Keyboard = new(Native.WH_KEYBOARD_LL, (_, key) => _active || (_quiz && IsSystemKey(key)));
    static readonly LowLevelHook Mouse = new(Native.WH_MOUSE_LL, (message, _) => _active && message != WM_MOUSEMOVE);
    static bool _active, _quiz;

    public static bool Active
    {
        get => _active;
        set
        {
            if (value == _active) return;
            _active = value;
            Keyboard.Enabled = _active || _quiz;
            Mouse.Enabled = value;
        }
    }

    /// <summary>
    /// During a quiz: typing and clicking stay allowed, but the keys that leave the quiz window
    /// (Win, Alt+Tab, Alt+Esc, Alt+F4, Ctrl+Esc) are swallowed.
    /// </summary>
    public static bool QuizMode
    {
        get => _quiz;
        set
        {
            if (value == _quiz) return;
            _quiz = value;
            Keyboard.Enabled = _active || _quiz;
        }
    }

    static bool IsSystemKey(IntPtr key)
    {
        int vk = Marshal.ReadInt32(key);
        int flags = Marshal.ReadInt32(key, 8);
        bool alt = (flags & LLKHF_ALTDOWN) != 0;
        bool ctrl = (Native.GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
        return vk is VK_LWIN or VK_RWIN
            || (alt && vk is VK_TAB or VK_ESCAPE or VK_F4)
            || (ctrl && vk == VK_ESCAPE);
    }

    sealed class LowLevelHook
    {
        readonly int _kind;
        readonly Func<int, IntPtr, bool> _swallow;
        readonly Native.LowLevelKeyboardProc _proc;
        IntPtr _hook;

        public LowLevelHook(int kind, Func<int, IntPtr, bool> swallow)
        {
            _kind = kind;
            _swallow = swallow;
            _proc = Callback;
        }

        public bool Enabled
        {
            set
            {
                // Windows silently drops low-level hooks that ever time out, so reinstall on each activation.
                if (_hook != IntPtr.Zero) Native.UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
                if (!value) return;
                _hook = Native.SetWindowsHookEx(_kind, _proc, Native.GetModuleHandle(null), 0);
                if (_hook == IntPtr.Zero) Log.Error($"Input hook {_kind} could not be installed");
            }
        }

        IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && _swallow(wParam.ToInt32(), lParam)) return new IntPtr(1);
            return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
        }
    }
}

/// <summary>Disables Task Manager for the current user while locked, and only undoes what it did itself.</summary>
static class TaskManagerPolicy
{
    const string PolicyKey = @"Software\Microsoft\Windows\CurrentVersion\Policies\System";
    const string OwnKey = @"Software\TeacherHelper";
    const string Marker = "TaskMgrDisabledByUs";

    public static void Disable()
    {
        try
        {
            using var policy = Registry.CurrentUser.CreateSubKey(PolicyKey);
            if (policy.GetValue("DisableTaskMgr") is not null) return;
            policy.SetValue("DisableTaskMgr", 1, RegistryValueKind.DWord);
            using var own = Registry.CurrentUser.CreateSubKey(OwnKey);
            own.SetValue(Marker, 1, RegistryValueKind.DWord);
        }
        catch (UnauthorizedAccessException)
        {
            // Common on school PCs; LockScreen closes Task Manager instead.
        }
        catch (Exception ex)
        {
            Log.Error("Could not disable Task Manager", ex);
        }
    }

    public static void Restore()
    {
        try
        {
            using var own = Registry.CurrentUser.OpenSubKey(OwnKey, writable: true);
            if (own?.GetValue(Marker) is not 1) return;
            using (var policy = Registry.CurrentUser.OpenSubKey(PolicyKey, writable: true))
                policy?.DeleteValue("DisableTaskMgr", throwOnMissingValue: false);
            own.DeleteValue(Marker, throwOnMissingValue: false);
        }
        catch (Exception ex)
        {
            Log.Error("Could not restore Task Manager", ex);
        }
    }
}
