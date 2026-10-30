using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

public sealed class SunshineAuthException : Exception
{
    public SunshineAuthException() : base("Sunshine rejected the user name / password") { }
}

/// <summary>Talks to the local Sunshine server (the streaming host running on the teacher PC).</summary>
static class Sunshine
{
    public static string InstallDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Sunshine");

    public static bool IsInstalled => File.Exists(Path.Combine(InstallDir, "sunshine.exe"));

    public static bool IsRunning()
    {
        var procs = Process.GetProcessesByName("sunshine");
        foreach (var p in procs) p.Dispose();
        return procs.Length > 0;
    }

    /// <summary>
    /// Completes a pending Moonlight pairing request (started on the student PC with the same PIN).
    /// Returns false when Sunshine has no pending request yet.
    /// </summary>
    public static async Task<bool> SendPinAsync(TeacherSettings settings, string pin, string clientName)
    {
        using var handler = new HttpClientHandler
        {
            // Sunshine uses a self-signed certificate; we only ever talk to this machine.
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true,
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        using var req = new HttpRequestMessage(HttpMethod.Post, settings.SunshineUrl.TrimEnd('/') + "/api/pin")
        {
            Content = JsonContent.Create(new { pin, name = clientName }),
        };
        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{settings.SunshineUser}:{settings.SunshinePassword}"));
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);

        using var resp = await http.SendAsync(req);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) throw new SunshineAuthException();
        var body = await resp.Content.ReadAsStringAsync();
        return resp.IsSuccessStatusCode && body.Contains("true", StringComparison.OrdinalIgnoreCase);
    }

    public static void OpenWebUi(TeacherSettings settings)
    {
        try { Process.Start(new ProcessStartInfo(settings.SunshineUrl) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("Opening Sunshine UI failed", ex); }
    }

    /// <summary>Classroom settings merged into sunshine.conf by the installer (needs administrator rights).</summary>
    static readonly (string Key, string Value)[] ClassroomConfig =
    {
        ("channels", "20"),                   // many students watching the same screen at once
        ("keyboard", "disabled"),             // students must never control the teacher PC
        ("mouse", "disabled"),
        ("controller", "disabled"),
        ("origin_web_ui_allowed", "pc"),      // Sunshine web page reachable from this PC only
    };

    /// <summary>Entry point for "TeacherHelper.Teacher.exe --configure-sunshine user password" (run elevated by the installer).</summary>
    public static int Configure(string user, string password)
    {
        try
        {
            if (!IsInstalled)
            {
                Log.Error("Sunshine is not installed");
                return 2;
            }

            var conf = Path.Combine(InstallDir, "config", "sunshine.conf");
            var lines = File.Exists(conf) ? File.ReadAllLines(conf).ToList() : new List<string>();
            foreach (var (key, value) in ClassroomConfig)
            {
                int i = lines.FindIndex(l => l.Split('=')[0].Trim().Equals(key, StringComparison.OrdinalIgnoreCase));
                var line = $"{key} = {value}";
                if (i >= 0) lines[i] = line; else lines.Add(line);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(conf)!);
            File.WriteAllLines(conf, lines);

            Run(Path.Combine(InstallDir, "sunshine.exe"), "--creds", user, password);
            JsonFile.Save(SunshineCredentials.FilePath, new SunshineCredentials { User = user, Password = password });

            Run("sc.exe", "stop", "SunshineService");
            Thread.Sleep(3000);
            Run("sc.exe", "start", "SunshineService");
            Log.Info("Sunshine configured for the classroom");
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error("Configuring Sunshine failed", ex);
            return 1;
        }
    }

    static void Run(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        if (!p.WaitForExit(30_000)) p.Kill();
    }
}

/// <summary>Start-with-Windows registration for the teacher app (current user).</summary>
static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "TeacherHelperTeacher";

    public static bool IsEnabled
    {
        get
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(Name) is string;
        }
    }

    public static void Set(bool enabled)
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled) k.SetValue(Name, $"\"{Environment.ProcessPath}\"");
            else k.DeleteValue(Name, throwOnMissingValue: false);
        }
        catch (Exception ex)
        {
            Log.Error("Autostart registration failed", ex);
        }
    }
}
