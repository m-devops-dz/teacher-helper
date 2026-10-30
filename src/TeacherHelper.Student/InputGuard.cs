using Microsoft.Win32;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// Swallows every keystroke (Win, Alt+Tab, Alt+F4, Ctrl+Esc, Ctrl+Shift+Esc...) while the screen is locked
/// or the teacher's screen is shown. Ctrl+Alt+Del cannot be blocked by any user-mode program.
/// </summary>
static class KeyboardBlocker
{
    static IntPtr _hook;
    static Native.LowLevelKeyboardProc? _proc;
    static bool _active;

    public static bool Active
    {
        get => _active;
        set
        {
            if (value == _active) return;
            _active = value;
            // Windows silently drops low-level hooks that ever time out, so (re)install on each activation.
            Uninstall();
            if (value) Install();
        }
    }

    static void Install()
    {
        _proc = Callback;
        _hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _proc, Native.GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero) Log.Error("Keyboard hook could not be installed");
    }

    public static void Uninstall()
    {
        if (_hook != IntPtr.Zero) Native.UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    static IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _active) return 1;
        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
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
