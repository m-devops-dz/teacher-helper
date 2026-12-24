using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>
/// Tells whether the teacher is typing in a password box, so that <see cref="KeyWatcher"/> does not show it to the class.
/// Windows' accessibility interface knows the password boxes of Windows, browsers and most programs, but not a
/// password asked in a console. No answer in time counts as a password box.
/// </summary>
static class PasswordBoxes
{
    static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(400);
    static Task<bool>? _pending;

    /// <summary>Another window came to the front: browsers build their accessibility data only once first asked.</summary>
    public static void Prepare()
    {
        if (_pending is null || _pending.IsCompleted) _pending = Task.Run(new Func<bool>(Ask));
    }

    /// <summary>Called from the worker thread of <see cref="KeyWatcher"/> only.</summary>
    public static bool HasFocus()
    {
        try
        {
            // An earlier question still open was about an earlier moment: let it end first.
            if (_pending is { IsCompleted: false } && !_pending.Wait(Patience)) return true;
            _pending = Task.Run(new Func<bool>(Ask));
            return !_pending.Wait(Patience) || _pending.Result;
        }
        catch (Exception ex)
        {
            Log.Error("Password box check failed", ex);
            return true;
        }
    }

    static bool Ask()
    {
        try
        {
            Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out uint pid);
            if (pid == Process.GetCurrentProcess().Id && Application.Current is { } app)
            {
                bool own = true;
                app.Dispatcher.Invoke(new Action(() => own = Keyboard.FocusedElement is PasswordBox), DispatcherPriority.Send);
                return own;
            }
            return AutomationElement.FocusedElement is { } focused
                && focused.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty) is true;
        }
        catch (ElementNotAvailableException)
        {
            return true; // the focus is moving
        }
    }
}
