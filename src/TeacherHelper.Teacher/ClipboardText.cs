using TeacherHelper.Shared;
using System.Threading;
using System.Windows;

namespace TeacherHelper.Teacher;

/// <summary>
/// Copy and paste that survive a busy clipboard. Another program (a clipboard manager, remote desktop, Office, an
/// antivirus) often holds the clipboard open for a moment, and WPF's Clipboard then fails at once with
/// CLIPBRD_E_CANT_OPEN — sometimes even after the text was put there. So: try again a few times, and accept a copy
/// whose text is on the clipboard anyway.
/// </summary>
static class ClipboardText
{
    const int Tries = 12;
    const int Pause = 60;

    /// <summary>Puts <paramref name="text"/> on the clipboard; throws only when it really could not.</summary>
    public static void Set(string text)
    {
        Exception? last = null;
        for (int i = 0; i < Tries; i++)
        {
            try
            {
                // copy: true keeps the text after the app closes.
                Clipboard.SetDataObject(text, true);
                return;
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or System.Runtime.InteropServices.ExternalException)
            {
                last = ex;
                if (Holds(text)) return;
                Thread.Sleep(Pause);
            }
        }
        try
        {
            System.Windows.Forms.Clipboard.SetDataObject(text, true, Tries, Pause);
            return;
        }
        catch (Exception ex)
        {
            last = ex;
        }
        if (Holds(text)) return;
        throw new InvalidOperationException(L.T("الحافظة مشغولة ببرنامج آخر. أعد المحاولة بعد لحظة."), last);
    }

    /// <summary>The text on the clipboard, or null when there is none or it stays busy.</summary>
    public static string? Get()
    {
        for (int i = 0; i < Tries; i++)
        {
            try
            {
                return Clipboard.ContainsText() ? Clipboard.GetText() : null;
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or System.Runtime.InteropServices.ExternalException)
            {
                Thread.Sleep(Pause);
            }
        }
        return System.Windows.Forms.Clipboard.ContainsText() ? System.Windows.Forms.Clipboard.GetText() : null;
    }

    static bool Holds(string text)
    {
        try { return Clipboard.ContainsText() && Clipboard.GetText() == text; }
        catch { return false; }
    }
}
