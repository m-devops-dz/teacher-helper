using System.Diagnostics;
using System.Runtime.InteropServices;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// The programs that have a file open (Excel keeps its workbook locked), through the Restart Manager (Vista and
/// later, so Windows 7 too). The agent runs as administrator: it can close them in the other seats of the PC as well.
/// </summary>
static class FileUsers
{
    /// <summary>Names of the programs using the file ("EXCEL.EXE"), empty when none or unknown.</summary>
    public static List<string> Names(string path) => Find(path).Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Kills the programs using the file (unsaved changes there are lost); the names of those closed.</summary>
    public static List<string> Close(string path)
    {
        var closed = new List<string>();
        foreach (var user in Find(path))
        {
            int pid = user.Pid;
            string name = user.Name;
            if (pid == Process.GetCurrentProcess().Id) continue;
            try
            {
                using var p = Process.GetProcessById(pid);
                p.Kill();
                p.WaitForExit(5000);
                closed.Add(name);
                Log.Info($"Closed {name} ({pid}): it had {path} open");
            }
            catch (Exception ex)
            {
                Log.Info($"Could not close {name} ({pid}) using {path}: {ex.Message}");
            }
        }
        return closed;
    }

    sealed class User
    {
        public int Pid;
        public string Name = "";
    }

    static List<User> Find(string path)
    {
        var found = new List<User>();
        if (RmStartSession(out uint session, 0, Guid.NewGuid().ToString("N")) != 0) return found;
        try
        {
            if (RmRegisterResources(session, 1, new[] { path }, 0, null, 0, null) != 0) return found;
            uint needed = 0, count = 0, reasons = 0;
            int rc = RmGetList(session, out needed, ref count, null, ref reasons);
            if (rc == ErrorMoreData && needed > 0)
            {
                var list = new RM_PROCESS_INFO[needed];
                count = needed;
                rc = RmGetList(session, out needed, ref count, list, ref reasons);
                if (rc == 0)
                {
                    for (int i = 0; i < count; i++)
                    {
                        var pid = list[i].Process.dwProcessId;
                        string name;
                        try
                        {
                            using var p = Process.GetProcessById(pid);
                            name = p.ProcessName + ".exe";
                        }
                        catch { name = list[i].strAppName; }
                        found.Add(new User { Pid = pid, Name = name });
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Info($"Restart Manager failed for {path}: {ex.Message}");
        }
        finally
        {
            RmEndSession(session);
        }
        return found;
    }

    const int ErrorMoreData = 234;

    [StructLayout(LayoutKind.Sequential)]
    struct RM_UNIQUE_PROCESS
    {
        public int dwProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct RM_PROCESS_INFO
    {
        public RM_UNIQUE_PROCESS Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strAppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string strServiceShortName;
        public int ApplicationType;
        public uint AppStatus;
        public uint TSSessionId;
        [MarshalAs(UnmanagedType.Bool)] public bool bRestartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, string strSessionKey);

    [DllImport("rstrtmgr.dll")]
    static extern int RmEndSession(uint pSessionHandle);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    static extern int RmRegisterResources(uint pSessionHandle, uint nFiles, string[] rgsFilenames, uint nApplications,
        RM_UNIQUE_PROCESS[]? rgApplications, uint nServices, string[]? rgsServiceNames);

    [DllImport("rstrtmgr.dll")]
    static extern int RmGetList(uint dwSessionHandle, out uint pnProcInfoNeeded, ref uint pnProcInfo,
        [In, Out] RM_PROCESS_INFO[]? rgAffectedApps, ref uint lpdwRebootReasons);
}
