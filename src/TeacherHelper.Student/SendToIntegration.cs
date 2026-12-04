using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using TeacherHelper.Shared;
using WinForms = System.Windows.Forms;

namespace TeacherHelper.Student;

/// <summary>
/// Registers the Windows Explorer "Send to -> إرسال إلى الأستاذ" shortcut for the current user and relays files
/// passed via <c>--send-to</c> to the already-running student agent in this Windows session.
/// </summary>
static class SendToIntegration
{
    const string ShortcutFileName = "إرسال إلى الأستاذ.lnk";
    const string OldShortcutFileName = "الأستاذ (قاعتي).lnk";

    static TcpListener? s_listener;
    static string? s_ipcPath;

    public static string SendToDirectory
    {
        get
        {
            var dir = Environment.GetFolderPath(Environment.SpecialFolder.SendTo);
            if (!string.IsNullOrWhiteSpace(dir)) return dir;

            var sb = new StringBuilder(520);
            if (SHGetFolderPathW(IntPtr.Zero, 0x0009 /* CSIDL_SENDTO */, IntPtr.Zero, 0, sb) >= 0 && sb.Length > 0)
                return sb.ToString();

            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return string.IsNullOrWhiteSpace(appData) ? "" : Path.Combine(appData, @"Microsoft\Windows\SendTo");
        }
    }

    public static string ShortcutPath => Path.Combine(SendToDirectory, ShortcutFileName);

    static string IpcFilePath =>
        Path.Combine(AppPaths.LocalDir, $"sendto-ipc-{Process.GetCurrentProcess().SessionId}.txt");

    public static void EnsureShortcut(string exePath)
    {
        try
        {
            var sendToDir = SendToDirectory;
            if (string.IsNullOrWhiteSpace(sendToDir)) return;
            Directory.CreateDirectory(sendToDir);

            var oldPath = Path.Combine(sendToDir, OldShortcutFileName);
            if (File.Exists(oldPath))
            {
                try { File.Delete(oldPath); } catch { }
            }

            var link = (IShellLinkW)new ShellLink();
            try
            {
                link.SetPath(exePath);
                link.SetArguments("--send-to");
                link.SetWorkingDirectory(Path.GetDirectoryName(exePath) ?? "");
                link.SetDescription("إرسال ملفات إلى الأستاذ (قاعتي)");
                link.SetIconLocation(exePath, 0);
                ((IPersistFile)link).Save(Path.Combine(sendToDir, ShortcutFileName), true);
            }
            finally
            {
                Marshal.FinalReleaseComObject(link);
            }

            SHChangeNotify(0x00001000 /* SHCNE_UPDATEDIR */, 0x0005 /* SHCNF_PATHW */, sendToDir, IntPtr.Zero);
            Log.Info($"SendTo shortcut ensured at {ShortcutPath}");
        }
        catch (Exception ex)
        {
            Log.Error("Creating SendTo shortcut failed", ex);
        }
    }

    public static void RemoveShortcut()
    {
        try
        {
            var dir = SendToDirectory;
            if (string.IsNullOrWhiteSpace(dir)) return;
            foreach (var name in new[] { ShortcutFileName, OldShortcutFileName })
            {
                var p = Path.Combine(dir, name);
                if (File.Exists(p)) File.Delete(p);
            }
            SHChangeNotify(0x00001000, 0x0005, dir, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            Log.Error("Removing SendTo shortcut failed", ex);
        }
    }

    public static void StartIpcServer(Func<IReadOnlyList<string>, string?> onPaths)
    {
        try
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var token = Crypto.NewNonce();
            var path = IpcFilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, $"{port}\n{token}\n", Encoding.UTF8);

            s_listener = listener;
            s_ipcPath = path;

            _ = Task.Run(async () =>
            {
                while (s_listener == listener)
                {
                    try
                    {
                        var tcp = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                        _ = Task.Run(() => HandleIpcClient(tcp, token, onPaths));
                    }
                    catch
                    {
                        break;
                    }
                }
            });
        }
        catch (Exception ex)
        {
            Log.Error("Starting SendTo IPC server failed", ex);
        }
    }

    public static void StopIpcServer()
    {
        var listener = s_listener;
        s_listener = null;
        try { listener?.Stop(); } catch { }
        try
        {
            if (s_ipcPath is not null && File.Exists(s_ipcPath)) File.Delete(s_ipcPath);
        }
        catch { }
    }

    static void HandleIpcClient(TcpClient tcp, string expectedToken, Func<IReadOnlyList<string>, string?> onPaths)
    {
        using (tcp)
        {
            try
            {
                tcp.ReceiveTimeout = 5000;
                tcp.SendTimeout = 5000;
                using var reader = new StreamReader(tcp.GetStream(), Encoding.UTF8, false, 4096, leaveOpen: true);
                using var writer = new StreamWriter(tcp.GetStream(), new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
                var token = reader.ReadLine();
                if (!Crypto.SameText(token, expectedToken))
                {
                    writer.WriteLine("ERR:غير مصرح");
                    return;
                }
                var paths = new List<string>();
                while (reader.ReadLine() is { } line)
                {
                    if (line.Length == 0) break;
                    paths.Add(line);
                }
                var err = onPaths(paths);
                writer.WriteLine(err is null ? "OK" : "ERR:" + err);
            }
            catch (Exception ex)
            {
                Log.Error("SendTo IPC client failed", ex);
            }
        }
    }

    public static void ForwardToRunning(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        try
        {
            var path = IpcFilePath;
            if (!File.Exists(path))
            {
                ShowError("برنامج التلميذ (قاعتي) غير شغّال حالياً.\nتأكد من تشغيل البرنامج واتصاله بالأستاذ ثم أعد المحاولة.");
                return;
            }
            var lines = File.ReadAllLines(path, Encoding.UTF8);
            if (lines.Length < 2 || !int.TryParse(lines[0].Trim(), out int port) || port <= 0)
            {
                ShowError("تعذر التواصل مع برنامج التلميذ.");
                return;
            }
            var token = lines[1].Trim();

            using var tcp = new TcpClient(AddressFamily.InterNetwork);
            if (!tcp.ConnectAsync(IPAddress.Loopback, port).Wait(3000))
            {
                ShowError("برنامج التلميذ (قاعتي) غير شغّال حالياً.");
                return;
            }
            tcp.ReceiveTimeout = 5000;
            tcp.SendTimeout = 5000;
            using var writer = new StreamWriter(tcp.GetStream(), new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(tcp.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
            writer.WriteLine(token);
            foreach (var p in paths) writer.WriteLine(p);
            writer.WriteLine();

            var reply = reader.ReadLine() ?? "";
            if (reply.StartsWith("ERR:", StringComparison.Ordinal))
                ShowError(reply.Substring(4));
        }
        catch (Exception ex)
        {
            Log.Error("Forwarding SendTo files failed", ex);
            ShowError("برنامج التلميذ (قاعتي) غير شغّال أو تعذر الاتصال به.");
        }
    }

    public static void ShowError(string message) =>
        WinForms.MessageBox.Show(message, AppInfo.Name, WinForms.MessageBoxButtons.OK, WinForms.MessageBoxIcon.Warning,
            WinForms.MessageBoxDefaultButton.Button1, WinForms.MessageBoxOptions.RightAlign | WinForms.MessageBoxOptions.RtlReading);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHGetFolderPathW(IntPtr hwndOwner, int nFolder, IntPtr hToken, uint dwFlags, StringBuilder pszPath);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern void SHChangeNotify(int wEventId, uint uFlags, [MarshalAs(UnmanagedType.LPWStr)] string dwItem1, IntPtr dwItem2);

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    class ShellLink { }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, int fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(IntPtr hwnd, int fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
