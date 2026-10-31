using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

public sealed class KnownStudent
{
    public string PcName { get; set; } = "";
    public string? Alias { get; set; }
    public string? LastIp { get; set; }
    public string? LastUser { get; set; }
}

/// <summary>Screen-sharing quality. Static screens (slides, code) use far less than the bitrate cap.</summary>
public sealed class StreamPreset
{
    public StreamPreset(string key, string label, int height, int fps, int bitrateKbps)
    {
        Key = key;
        Label = label;
        Height = height;
        Fps = fps;
        BitrateKbps = bitrateKbps;
    }

    public string Key { get; }
    public string Label { get; }
    public int Height { get; }
    public int Fps { get; }
    public int BitrateKbps { get; }
}

/// <summary>Teacher settings, %AppData%\TeacherHelper\teacher.json.</summary>
public sealed class TeacherSettings
{
    public static readonly StreamPreset[] Presets =
    {
        new("low", "منخفضة — 576p، 10 صور/ث، حتى 0.6 ميغابت (شبكة ضعيفة جداً)", 576, 10, 600),
        new("medium", "متوسطة — 720p، 15 صورة/ث، حتى 1 ميغابت (موصى بها)", 720, 15, 1000),
        new("high", "عالية — 900p، 15 صورة/ث، حتى 2 ميغابت (شبكة جيدة)", 900, 15, 2000),
    };

    public static readonly string[] DefaultAlwaysClose =
    {
        "winword", "excel", "powerpnt", "msaccess", "mspub", "onenote", "notepad", "wordpad", "write", "mspaint",
        "chrome", "msedge", "firefox", "opera", "brave", "iexplore", "AcroRd32", "Acrobat", "vlc", "wmplayer",
        "CalculatorApp", "Calculator", "calc", "Scratch 3", "Scratch Desktop", "soffice.bin",
    };

    public string? ClassPassword { get; set; }
    public string TeacherName { get; set; } = Environment.MachineName;

    public string LockText { get; set; } = "تابع مع الأستاذ";
    public double LockFontSize { get; set; } = 64;

    public string StreamQuality { get; set; } = "medium";

    /// <summary>One copy of the stream for the whole class; PCs that do not receive it switch to unicast.</summary>
    public bool Multicast { get; set; } = true;

    /// <summary>Encoder / capture method found to work on this PC (detected once, see <see cref="ScreenCaster"/>).</summary>
    public string? Encoder { get; set; }
    public string? Capture { get; set; }

    public List<string> AlwaysClose { get; set; } = new(DefaultAlwaysClose);
    public List<string> ProtectedApps { get; set; } = new();
    public bool LockAfterClean { get; set; }

    public double TileWidth { get; set; } = 200;
    public List<KnownStudent> Students { get; set; } = new();

    [System.Web.Script.Serialization.ScriptIgnore]
    public StreamPreset Preset => Presets.FirstOrDefault(p => p.Key == StreamQuality) ?? Presets[1];

    public static string FilePath => Path.Combine(AppPaths.RoamingDir, "teacher.json");
    public static string LockImagePath => Path.Combine(AppPaths.RoamingDir, "lock-image.jpg");

    public static TeacherSettings Load()
    {
        var s = JsonFile.Load<TeacherSettings>(FilePath);
        // First run: take the class password written by the installer.
        s.ClassPassword ??= ClassFile.Load().ClassPassword;
        return s;
    }

    public void Save()
    {
        try { JsonFile.Save(FilePath, this); }
        catch (Exception ex) { Log.Error("Saving teacher settings failed", ex); }
    }
}
