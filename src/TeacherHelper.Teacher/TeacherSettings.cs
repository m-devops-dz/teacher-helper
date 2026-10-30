using System.IO;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

public sealed class KnownStudent
{
    public string PcName { get; set; } = "";
    public string? Alias { get; set; }
    public string? LastIp { get; set; }
    public string? LastUser { get; set; }
}

public sealed record StreamPreset(string Key, string Label, int Width, int Height, int Fps, int BitrateKbps);

/// <summary>Teacher settings, %AppData%\TeacherHelper\teacher.json.</summary>
public sealed class TeacherSettings
{
    public static readonly StreamPreset[] Presets =
    {
        new("low", "منخفضة — 720p، 1 ميغابت (شبكة ضعيفة جداً)", 1280, 720, 30, 1000),
        new("medium", "متوسطة — 720p، 1.5 ميغابت (موصى بها)", 1280, 720, 30, 1500),
        new("high", "عالية — 1080p، 3 ميغابت (شبكة جيدة)", 1920, 1080, 30, 3000),
    };

    public static readonly string[] DefaultAlwaysClose =
    {
        "winword", "excel", "powerpnt", "msaccess", "mspub", "onenote", "notepad", "wordpad", "write", "mspaint",
        "chrome", "msedge", "firefox", "opera", "brave", "iexplore", "AcroRd32", "Acrobat", "vlc", "wmplayer",
        "CalculatorApp", "Calculator", "Scratch 3", "Scratch Desktop", "soffice.bin",
    };

    public string? ClassPassword { get; set; }
    public string TeacherName { get; set; } = Environment.MachineName;

    public string LockText { get; set; } = "تابع مع الأستاذ";
    public double LockFontSize { get; set; } = 64;

    public string StreamQuality { get; set; } = "medium";
    public string StreamApp { get; set; } = Defaults.StreamApp;

    public List<string> AlwaysClose { get; set; } = new(DefaultAlwaysClose);
    public List<string> ProtectedApps { get; set; } = new();
    public bool LockAfterClean { get; set; }

    public string SunshineUrl { get; set; } = "https://localhost:47990";
    public string? SunshineUser { get; set; }
    public string? SunshinePassword { get; set; }

    public double TileWidth { get; set; } = 200;
    public List<KnownStudent> Students { get; set; } = new();

    public StreamPreset Preset => Presets.FirstOrDefault(p => p.Key == StreamQuality) ?? Presets[1];

    public static string FilePath => Path.Combine(AppPaths.RoamingDir, "teacher.json");
    public static string LockImagePath => Path.Combine(AppPaths.RoamingDir, "lock-image.jpg");

    public static TeacherSettings Load()
    {
        var s = JsonFile.Load<TeacherSettings>(FilePath);
        // First run: take the class password and Sunshine credentials written by the installer.
        s.ClassPassword ??= ClassFile.Load().ClassPassword;
        if (string.IsNullOrEmpty(s.SunshineUser))
        {
            var creds = SunshineCredentials.Load();
            s.SunshineUser = creds.User;
            s.SunshinePassword = creds.Password;
        }
        return s;
    }

    public void Save()
    {
        try { JsonFile.Save(FilePath, this); }
        catch (Exception ex) { Log.Error("Saving teacher settings failed", ex); }
    }
}

/// <summary>Sunshine web-UI credentials, written by the installer to %ProgramData%\TeacherHelper\sunshine.json.</summary>
public sealed class SunshineCredentials
{
    public string? User { get; set; }
    public string? Password { get; set; }

    public static string FilePath => Path.Combine(AppPaths.MachineDir, "sunshine.json");
    public static SunshineCredentials Load() => JsonFile.Load<SunshineCredentials>(FilePath);
}
