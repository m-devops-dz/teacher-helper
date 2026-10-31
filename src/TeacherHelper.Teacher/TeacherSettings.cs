using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

public sealed class KnownStudent
{
    public string PcName { get; set; } = "";
    public string? Mac { get; set; }
    public DateTime? LastSeen { get; set; }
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
        // Text is only sharp at the screen's own resolution: scaling down and then back up to the student's full
        // screen blurs it. "medium" therefore keeps every usual screen (up to 1080p) at its native size.
        new("low", "منخفضة — 720p، 10 صور/ث، حتى 0.8 ميغابت (شبكة ضعيفة جداً، النص أقل وضوحاً)", 720, 10, 800),
        new("medium", "متوسطة — دقة الشاشة الأصلية حتى 1080p، 15 صورة/ث، حتى 1.5 ميغابت (موصى بها)", 1080, 15, 1500),
        new("high", "عالية — دقة الشاشة الأصلية حتى 1440p، 15 صورة/ث، حتى 3 ميغابت (شبكة جيدة)", 1440, 15, 3000),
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

    /// <summary>Tile order: <see cref="StudentSort"/>.</summary>
    public string SortBy { get; set; } = StudentSort.Name;

    /// <summary>Small live pictures of the student screens.</summary>
    public bool Thumbnails { get; set; } = true;
    public int ThumbnailSeconds { get; set; } = 3;

    /// <summary>Last things started with "Run" (newest first).</summary>
    public List<RunPayload> RecentRuns { get; set; } = new();

    /// <summary>Last destination used to send files (<see cref="FileDestination.Desktop"/> or a folder).</summary>
    public string FileDestination { get; set; } = Shared.FileDestination.Desktop;
    public bool FileOverwrite { get; set; }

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
