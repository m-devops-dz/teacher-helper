using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// The agent runs as administrator (see <see cref="StudentTask"/>). What it opens for the student (a website, a
/// program, a folder) must not: browsers warn, and the student would get an administrator program. Those are started
/// by the desktop's Explorer instead, with the student's normal rights (its IShellDispatch2.ShellExecute).
/// </summary>
static class ShellLauncher
{
    public static bool IsElevated { get; } = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    /// <summary>
    /// The user signed in to this Windows session (the seat), which is not always the account this process runs as:
    /// on a multiseat PC an agent started "as administrator" on seat1 runs as the admin account. Falls back to the
    /// process's own account.
    /// </summary>
    public static string SessionUser
    {
        get
        {
            try
            {
                if (WTSQuerySessionInformation(IntPtr.Zero, -1, WtsUserName, out var buffer, out _) && buffer != IntPtr.Zero)
                {
                    try
                    {
                        var name = Marshal.PtrToStringUni(buffer);
                        if (!string.IsNullOrWhiteSpace(name)) return name!;
                    }
                    finally
                    {
                        WTSFreeMemory(buffer);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Info($"Session user unknown: {ex.Message}");
            }
            return Environment.UserName;
        }
    }

    /// <summary>
    /// Nobody sees this session: a multiseat seat that was stopped (MultiSeat disconnects it, programs keep running),
    /// or a user switched away. Nothing can be captured from its screen then.
    /// </summary>
    public static bool SessionDisconnected
    {
        get
        {
            try
            {
                if (!WTSQuerySessionInformation(IntPtr.Zero, -1, WtsConnectState, out var buffer, out _) || buffer == IntPtr.Zero) return false;
                try { return Marshal.ReadInt32(buffer) == WtsDisconnected; }
                finally { WTSFreeMemory(buffer); }
            }
            catch
            {
                return false;
            }
        }
    }

    const int WtsUserName = 5, WtsConnectState = 8, WtsDisconnected = 4;

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool WTSQuerySessionInformation(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytes);

    [DllImport("wtsapi32.dll")]
    static extern void WTSFreeMemory(IntPtr memory);

    /// <summary>Like ShellExecute; as the normal user when possible, else (no Explorer running) as this process.</summary>
    public static void Open(string file, string? arguments = null, string? directory = null)
    {
        if (IsElevated)
        {
            try
            {
                ShellExecuteAsUser(file, arguments ?? "", directory ?? "");
                Log.Info($"Run (as the student): {file} {arguments}");
                return;
            }
            catch (Exception ex)
            {
                Log.Info($"Explorer could not start {file} ({ex.Message}): started by the agent instead");
            }
        }
        var psi = new ProcessStartInfo(file, arguments ?? "") { UseShellExecute = true };
        if (!string.IsNullOrEmpty(directory)) psi.WorkingDirectory = directory;
        Log.Info($"Run: {file} {arguments}");
        Process.Start(psi)?.Dispose();
    }

    static void ShellExecuteAsUser(string file, string arguments, string directory)
    {
        // The desktop window's folder view, then its Shell.Application object, which lives in Explorer.
        dynamic shellWindows = Activator.CreateInstance(Type.GetTypeFromCLSID(ShellWindowsClsid)!)!;
        int hwnd = 0;
        object desktop = shellWindows.FindWindowSW(CsidlDesktop, null, SwcDesktop, ref hwnd, SwfoNeedDispatch)
                         ?? throw new InvalidOperationException("no desktop window");
        try
        {
            var browser = (IShellBrowser)((IServiceProvider)desktop).QueryService(TopLevelBrowserSid, typeof(IShellBrowser).GUID);
            browser.QueryActiveShellView(out var view);
            view.GetItemObject(SvgioBackground, typeof(IDispatch).GUID, out var background);
            dynamic folderView = background;
            dynamic shell = folderView.Application;
            shell.ShellExecute(file, arguments, directory, "", SwShowNormal);
        }
        finally
        {
            Marshal.FinalReleaseComObject(desktop);
        }
    }

    static readonly Guid ShellWindowsClsid = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    static readonly Guid TopLevelBrowserSid = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    const int CsidlDesktop = 0, SwcDesktop = 8, SwfoNeedDispatch = 1, SvgioBackground = 0, SwShowNormal = 1;

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IServiceProvider
    {
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object QueryService([MarshalAs(UnmanagedType.LPStruct)] Guid service, [MarshalAs(UnmanagedType.LPStruct)] Guid riid);
    }

    [ComImport, Guid("00020400-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    interface IDispatch
    {
    }

    /// <summary>Only QueryActiveShellView is called; the other slots keep the vtable order.</summary>
    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellBrowser
    {
        void GetWindow(out IntPtr hwnd);
        void ContextSensitiveHelp(bool enterMode);
        void InsertMenusSB(IntPtr menu, IntPtr widths);
        void SetMenuSB(IntPtr menu, IntPtr olemenu, IntPtr activeObject);
        void RemoveMenusSB(IntPtr menu);
        void SetStatusTextSB(IntPtr text);
        void EnableModelessSB(bool enable);
        void TranslateAcceleratorSB(IntPtr msg, ushort id);
        void BrowseObject(IntPtr pidl, uint flags);
        void GetViewStateStream(uint mode, out IntPtr stream);
        void GetControlWindow(uint id, out IntPtr hwnd);
        void SendControlMsg(uint id, uint msg, IntPtr wParam, IntPtr lParam, out IntPtr result);
        void QueryActiveShellView(out IShellView view);
    }

    /// <summary>Only GetItemObject is called; the other slots keep the vtable order.</summary>
    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellView
    {
        void GetWindow(out IntPtr hwnd);
        void ContextSensitiveHelp(bool enterMode);
        void TranslateAccelerator(IntPtr msg);
        void EnableModeless(bool enable);
        void UIActivate(uint state);
        void Refresh();
        void CreateViewWindow(IntPtr previous, IntPtr settings, IntPtr browser, IntPtr rect, out IntPtr hwnd);
        void DestroyViewWindow();
        void GetCurrentInfo(IntPtr settings);
        void AddPropertySheetPages(uint reserved, IntPtr callback, IntPtr lParam);
        void SaveViewState();
        void SelectItem(IntPtr pidl, uint flags);
        void GetItemObject(uint item, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }
}
