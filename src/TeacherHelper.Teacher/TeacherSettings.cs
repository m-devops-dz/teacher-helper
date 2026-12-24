using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

public sealed class KnownStudent
{
    public string PcName { get; set; } = "";
    public string? Mac { get; set; }

    /// <summary>Multiseat PC: the Windows user of this seat (null = the whole PC), see <see cref="StudentItem.Seat"/>.</summary>
    public string? Seat { get; set; }
    public DateTime? LastSeen { get; set; }
    public string? Alias { get; set; }
    public string? LastIp { get; set; }
    public string? LastUser { get; set; }

    /// <summary>Place on the room plan, in tiles (null: not placed yet).</summary>
    public double? RoomX { get; set; }
    public double? RoomY { get; set; }
}

/// <summary>A website / program / folder / command the teacher keeps in the "Run" dialog, under a name.</summary>
public sealed class SavedRun
{
    public string Name { get; set; } = "";
    public string Kind { get; set; } = RunKind.Website;
    public string Target { get; set; } = "";
    public string? Arguments { get; set; }

    /// <summary>A command that runs with administrator rights.</summary>
    public bool Admin { get; set; }

    [System.Web.Script.Serialization.ScriptIgnore]
    public string Label => L.Iso(Name) + "   —   " + (Admin ? L.T("(مسؤول) ") : "") + Target + (string.IsNullOrEmpty(Arguments) ? "" : " " + Arguments);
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
    // Built on first use, after Load set the language (a static field would be made before, in Arabic).
    static StreamPreset[]? _presets;

    public static StreamPreset[] Presets => _presets ??= new StreamPreset[]
    {
        // Text is only sharp at the screen's own resolution: scaling down and then back up to the student's full
        // screen blurs it. "medium" therefore keeps every usual screen (up to 1080p) at its native size.
        new("low", L.T("منخفضة — 720p، 10 صور/ث، حتى 0.8 ميغابت (شبكة ضعيفة جداً، النص أقل وضوحاً)"), 720, 10, 800),
        new("medium", L.T("متوسطة — دقة الشاشة الأصلية حتى 1080p، 15 صورة/ث، حتى 1.5 ميغابت (موصى بها)"), 1080, 15, 1500),
        new("high", L.T("عالية — دقة الشاشة الأصلية حتى 1440p، 15 صورة/ث، حتى 3 ميغابت (شبكة جيدة)"), 1440, 15, 3000),
    };

    public static readonly string[] DefaultAlwaysClose =
    {
        "winword", "excel", "powerpnt", "msaccess", "mspub", "onenote", "notepad", "wordpad", "write", "mspaint",
        "chrome", "msedge", "firefox", "opera", "brave", "iexplore", "AcroRd32", "Acrobat", "vlc", "wmplayer",
        "CalculatorApp", "Calculator", "calc", "Scratch 3", "Scratch Desktop", "soffice.bin",
        "algobox", "larp", "algodz",
    };

    /// <summary>Added to the default list in 1.3.80: also put once into the lists saved before.</summary>
    static readonly string[] AlwaysCloseSince1380 = { "algobox", "larp", "algodz" };

    public string? ClassPassword { get; set; }

    /// <summary>
    /// The program's language ("ar", "fr", "en", "ru"; 1.3.69+), also sent to the students. Empty: the one picked in the
    /// setup (<see cref="L.MachineDefault"/>), else Arabic. Changing it restarts the program.
    /// </summary>
    public string Language { get; set; } = "";
    public string TeacherName { get; set; } = Environment.MachineName;

    public string LockText { get; set; } = L.T("تابع مع الأستاذ");
    public double LockFontSize { get; set; } = 64;

    /// <summary>Ready-made lock texts: right-click on "Lock", and Settings > Lock.</summary>
    public static string[] LockSuggestions => new[]
    {
        L.T("تابع مع الأستاذ"), L.T("اكتب الدرس"), L.T("انتبه إلى الشرح"), L.T("انظر إلى السبورة"), L.T("افتح الكراس"),
        L.T("الهدوء من فضلكم"), L.T("ارفع يدك للإجابة"), L.T("استراحة قصيرة"), L.T("انتهت الحصة، رتّب مكانك"),
    };

    /// <summary>The teacher's own lock texts typed from the "Lock" menu, newest first.</summary>
    public List<string> RecentLockTexts { get; set; } = new();
    public const int MaxRecentLockTexts = 5;

    public string StreamQuality { get; set; } = "medium";

    /// <summary>Frames per second chosen by the teacher; null = the quality preset's own.</summary>
    public int? Fps { get; set; }

    /// <summary>Custom bitrate cap (kbps) for video and RDP; null = the quality preset's own. 2 Mbit/s by default (1.3.64).</summary>
    public int? BitrateKbps { get; set; } = DefaultBitrateKbps;

    public const int DefaultBitrateKbps = 2000;

    /// <summary>Set once <see cref="BitrateKbps"/> got the 1.3.64 default where no cap was set.</summary>
    public bool BitrateDefaultReviewed { get; set; }

    /// <summary>Use 8-bit color in RDP (faster on weak Wi-Fi, less color fidelity) instead of 16-bit.</summary>
    public bool Rdp8BitColor { get; set; }

    public static readonly int[] FpsChoices = { 5, 10, 15, 20, 25, 30 };

    /// <summary>The mouse pointer is sent apart from the video and drawn by each student: smooth at any frame rate.</summary>
    public bool SeparateCursor { get; set; } = true;

    /// <summary>While sharing, the teacher's clicks are shown to the students (a small mouse beside the pointer).</summary>
    public bool ShowClicks { get; set; } = true;

    public const string KeysBig = "big", KeysFull = "full", KeysLeft = "left";

    /// <summary>While sharing, the keys the teacher presses are shown on the screen (<see cref="KeyOverlay"/>).</summary>
    public bool ShowKeys { get; set; } = true;

    /// <summary>Also the letters, digits and signs typed (not in password boxes); false: shortcuts and special keys only.</summary>
    public bool ShowTyping { get; set; } = true;

    public const int MinKeysSize = 40, MaxKeysSize = 160;

    /// <summary>Size of the keys shown, in percent of the normal size.</summary>
    public int KeysSize { get; set; } = 100;

    /// <summary>"big" (large yellow keys, default), "full" (whole keyboard) or "left" (its left part). Kept while ShowKeys is off.</summary>
    public string KeysStyle { get; set; } = KeysBig;

    /// <summary>
    /// One copy of the stream for the whole class; PCs that do not receive it switch to unicast. Off by default:
    /// many Wi-Fi access points send multicast so slowly that the shared screen becomes unusable.
    /// </summary>
    public bool Multicast { get; set; }

    public const string ShareVideo = "video";
    public const string ShareRdp = "rdp";

    /// <summary>
    /// How the teacher's screen reaches the students: "video" (FFmpeg + H.264, default) or "rdp" (experimental:
    /// Windows Desktop Sharing API, only the changed parts of the screen are sent).
    /// </summary>
    public string ShareMethod { get; set; } = ShareVideo;

    /// <summary>Set once <see cref="Multicast"/> follows the new default (off); before 1.3.2 it was on by default.</summary>
    public bool MulticastReviewed { get; set; }

    /// <summary>Encoder / capture method found to work on this PC (detected once, see <see cref="ScreenCaster"/>).</summary>
    public string? Encoder { get; set; }
    public string? Capture { get; set; }

    public List<string> AlwaysClose { get; set; } = new(DefaultAlwaysClose);
    public bool AlwaysClose1380 { get; set; }
    public List<string> ProtectedApps { get; set; } = new();
    public bool LockAfterClean { get; set; }

    /// <summary>Windows policies on the student accounts, sent to every PC (<see cref="RestrictionsPayload"/>).</summary>
    public bool BlockCtrlAltDel { get; set; }
    public bool DisableTaskManager { get; set; }
    public bool HideNetworkIcon { get; set; }
    public bool KeepAwake { get; set; } = true;

    /// <summary>Before 1.3.80, only French and Arabic: read once into the three settings below (<see cref="Load"/>).</summary>
    public bool KeyboardsFrArOnly { get; set; }
    public bool KeyboardsAddFrAr { get; set; }

    /// <summary>Allowed keyboards, as in <see cref="RestrictionsPayload.KeyboardsAllowed"/>; null = never chosen.</summary>
    public List<string>? KeyboardsAllowed { get; set; }
    public bool KeyboardsRemoveOthers { get; set; }
    public bool KeyboardsAddMissing { get; set; }

    /// <summary>The allowed keyboards are French and Arabic ones, both: students older than 1.3.80 can apply that.</summary>
    [System.Web.Script.Serialization.ScriptIgnore]
    public bool KeyboardsAreFrenchArabic =>
        AddonKeyboards && KeyboardsAllowed is { } k && k.Select(KeyboardLayouts.Primary).Distinct().OrderBy(p => p).SequenceEqual(new[] { 0x01, 0x0C });

    /// <summary>Wi-Fi networks the students may use (empty = not checked), see <see cref="RestrictionsPayload"/>.</summary>
    public List<string> AllowedSsids { get; set; } = new();
    public string WifiWarning { get; set; } = "";
    public int WifiReturnSeconds { get; set; } = 3;

    /// <summary>Airplane mode cannot be turned on while <see cref="AllowedSsids"/> is set (Windows 8–11).</summary>
    public bool BlockAirplaneMode { get; set; } = true;

    public static string DefaultWifiWarning => L.T("لا يُسمح بتغيير شبكة الواي فاي أثناء الحصة. سيتم إرجاعك إلى شبكة القسم.");
    public static readonly int[] WifiReturnChoices = { 3, 10, 30 };

    /// <summary>The student sees a small "the teacher is watching" badge while the teacher watches their screen.</summary>
    public bool ShowViewNotice { get; set; } = true;

    /// <summary>Viewer: the big pointer also shows on the student's screen while the teacher controls that PC.</summary>
    public bool PointerWhileControlling { get; set; }

    /// <summary>Minutes without keyboard / mouse before a tile shows "idle"; 0 = never.</summary>
    public int IdleMinutes { get; set; } = 3;
    public static readonly int[] IdleChoices = { 0, 2, 3, 5, 10 };

    public double TileWidth { get; set; } = 200;

    /// <summary>Tile order: <see cref="StudentSort"/>.</summary>
    public string SortBy { get; set; } = StudentSort.Name;
    public bool SortDescending { get; set; }

    /// <summary>Small live pictures of the student screens.</summary>
    public bool Thumbnails { get; set; } = true;

    /// <summary>Where the teacher last opened a quiz from, and the last quiz opened or saved (the editor starts there).</summary>
    public string? LastQuizFolder { get; set; }
    public string? LastQuizFile { get; set; }

    /// <summary>What was entered last time a quiz was sent (kind, class, group, text size), and the classes used before.</summary>
    public QuizSetup LastQuizSetup { get; set; } = new();

    /// <summary>Quiz reports: one long picture (PNG) per student too, besides the A4 PDF.</summary>
    public bool QuizReportPictures { get; set; }
    public List<string> RecentQuizClasses { get; set; } = new();
    public int ThumbnailSeconds { get; set; } = 3;

    /// <summary>Last things started with "Run" (newest first).</summary>
    public List<RunPayload> RecentRuns { get; set; } = new();

    /// <summary>Number of the last request signed with the teacher key (<see cref="AdminRequest.Seq"/>): only grows.</summary>
    public long AdminSeq { get; set; }

    /// <summary>Commands saved by name in the "Run" dialog (kept until deleted).</summary>
    public List<SavedRun> SavedRuns { get; set; } = new();

    /// <summary>To-do lists saved by name (kept until deleted).</summary>
    public List<SavedTodo> SavedTodos { get; set; } = new();

    /// <summary>The list on the students' screens now (null: none).</summary>
    public ActiveTodo? ActiveTodo { get; set; }

    /// <summary>A PC that ticks nothing new for this long stands out on the dashboard.</summary>
    public int TodoStallMinutes { get; set; } = 5;
    public static readonly int[] TodoStallChoices = { 3, 5, 10, 15, 20 };

    /// <summary>Last destination used to send files (<see cref="FileDestination.Desktop"/> or a folder).</summary>
    public string FileDestination { get; set; } = Shared.FileDestination.Desktop;
    public bool FileOverwrite { get; set; }

    /// <summary>With <see cref="FileOverwrite"/>: close the program that has the old file open (Excel...) on the PC.</summary>
    public bool FileCloseUsers { get; set; }

    /// <summary>Whether students are allowed to send files to the teacher.</summary>
    public bool AllowStudentFiles { get; set; } = true;

    /// <summary>Where files sent by students are saved (empty = Desktop\ملفات التلاميذ).</summary>
    public string StudentFilesFolder { get; set; } = "";

    /// <summary>Maximum total size (in MB) allowed per student upload; 0 = unlimited.</summary>
    public int StudentFilesMaxMb { get; set; } = 100;

    [System.Web.Script.Serialization.ScriptIgnore]
    public string EffectiveStudentFilesFolder =>
        string.IsNullOrWhiteSpace(StudentFilesFolder)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), L.T("ملفات التلاميذ"))
            : Environment.ExpandEnvironmentVariables(StudentFilesFolder.Trim());

    // ---- add-ons (1.3.64): features few classes need, hidden until turned on in Settings > Add-ons. Off by default,
    // after an upgrade too; the options of an add-on are kept, so turning it on again brings them back.

    /// <summary>Restart with / without Deep Freeze, the "frozen" column, filter and badges.</summary>
    public bool AddonDeepFreeze { get; set; }

    /// <summary>
    /// "تجميد قاعتي" (1.3.66+): install it on the PCs, restart with / without freezing, panel password, uninstall
    /// (power menu); the "frozen" column, filter and badges like <see cref="AddonDeepFreeze"/>.
    /// </summary>
    public bool AddonFreez { get; set; }

    /// <summary>Allowed keyboards (<see cref="KeyboardsAllowed"/>).</summary>
    public bool AddonKeyboards { get; set; }

    /// <summary>Screen resolution of the student PCs (right-click on a PC).</summary>
    public bool AddonResolution { get; set; }

    /// <summary>Wake-on-LAN (<see cref="WakeOnStart"/>, power menu).</summary>
    public bool AddonWake { get; set; }

    [System.Web.Script.Serialization.ScriptIgnore]
    public bool UseRdp => ShareMethod == ShareRdp;

    /// <summary>Wake-on-LAN to every known PC when the teacher program starts (PCs set up for it in the BIOS wake).</summary>
    public bool WakeOnStart { get; set; } = true;

    /// <summary>"Use a network cable" tip: first day it was shown, last day shown (daily the first week, then monthly).</summary>
    public DateTime? WiredTipFirst { get; set; }
    public DateTime? WiredTipLast { get; set; }

    public List<KnownStudent> Students { get; set; } = new();

    /// <summary>The teacher's groups: students, the PC each one sits at, weekly hours, attendance.</summary>
    public List<SchoolClass> Classes { get; set; } = new();

    /// <summary>The dashboard shows the room plan instead of the tiles in rows.</summary>
    public bool RoomView { get; set; }

    /// <summary>The dashboard shows a table of the PCs (name, IP, version, program...) instead of pictures.</summary>
    public bool DetailsView { get; set; }

    [System.Web.Script.Serialization.ScriptIgnore]
    public StreamPreset Preset => Presets.FirstOrDefault(p => p.Key == StreamQuality) ?? Presets[1];

    /// <summary>What the screen caster uses: the preset with the teacher's frame rate and bitrate cap.</summary>
    [System.Web.Script.Serialization.ScriptIgnore]
    public StreamPreset StreamSettings =>
        (Fps is int fps && fps > 0) || (BitrateKbps is int kbps && kbps > 0)
            ? new StreamPreset(Preset.Key, Preset.Label, Preset.Height,
                Fps is int f && f > 0 ? f : Preset.Fps,
                BitrateKbps is int b && b > 0 ? b : Preset.BitrateKbps)
            : Preset;

    public static string FilePath => Path.Combine(AppPaths.RoamingDir, "teacher.json");
    public static string LockImagePath => Path.Combine(AppPaths.RoamingDir, "lock-image.jpg");

    public static TeacherSettings Load()
    {
        var s = JsonFile.Load<TeacherSettings>(FilePath);
        // First run: take the class password written by the installer.
        s.ClassPassword ??= ClassFile.Load().ClassPassword;
        L.Set(L.Normalize(s.Language) is { Length: > 0 } language ? language : L.MachineDefault());
        // Texts saved as the default of some language: the default of this one (they were never typed by the teacher).
        if (L.IsDefault(s.LockText, "تابع مع الأستاذ")) s.LockText = L.T("تابع مع الأستاذ");
        if (string.IsNullOrWhiteSpace(s.WifiWarning) || L.IsDefault(s.WifiWarning, "لا يُسمح بتغيير شبكة الواي فاي أثناء الحصة. سيتم إرجاعك إلى شبكة القسم."))
            s.WifiWarning = DefaultWifiWarning;
        if (!s.MulticastReviewed)
        {
            // Older versions turned multicast on for everybody: start once from the new default (off).
            s.Multicast = false;
            s.MulticastReviewed = true;
        }
        if (s.KeyboardsAllowed is null && (s.KeyboardsFrArOnly || s.KeyboardsAddFrAr))
        {
            s.KeyboardsAllowed = KeyboardLayouts.FrenchArabic.ToList();
            s.KeyboardsRemoveOthers = s.KeyboardsFrArOnly;
            s.KeyboardsAddMissing = s.KeyboardsAddFrAr;
        }
        if (!s.AlwaysClose1380)
        {
            // Once: a teacher who then takes one out of the list does not get it back.
            foreach (var name in AlwaysCloseSince1380)
                if (!s.AlwaysClose.Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase) || n.Equals(name + ".exe", StringComparison.OrdinalIgnoreCase)))
                    s.AlwaysClose.Add(name);
            s.AlwaysClose1380 = true;
        }
        if (!s.BitrateDefaultReviewed)
        {
            s.BitrateKbps ??= DefaultBitrateKbps;
            s.BitrateDefaultReviewed = true;
        }
        return s;
    }

    public void Save()
    {
        try { JsonFile.Save(FilePath, this); }
        catch (Exception ex) { Log.Error("Saving teacher settings failed", ex); }
    }
}
