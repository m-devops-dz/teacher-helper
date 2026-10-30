using System.IO;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>Optional machine-wide tuning, %ProgramData%\TeacherHelper\student.json (all fields optional).</summary>
public sealed class StudentConfig
{
    /// <summary>Full path to Moonlight.exe; empty = look in the default install folders.</summary>
    public string? MoonlightPath { get; set; }

    /// <summary>Extra command-line arguments appended to "Moonlight.exe stream ...".</summary>
    public List<string> MoonlightExtraArgs { get; set; } = new();

    /// <summary>Unlock and stop viewing when the teacher has been unreachable this long. 0 = never.</summary>
    public int AutoUnlockMinutes { get; set; } = 5;

    public static string FilePath => Path.Combine(AppPaths.MachineDir, "student.json");

    public static StudentConfig Load() => JsonFile.Load<StudentConfig>(FilePath);
}

/// <summary>Per-user state the agent remembers between runs, %LocalAppData%\TeacherHelper\state.json.</summary>
public sealed class LocalState
{
    public string? LockImageHash { get; set; }
    public List<string> PairedTeachers { get; set; } = new();

    public static string FilePath => Path.Combine(AppPaths.LocalDir, "state.json");
    public static string LockImagePath => Path.Combine(AppPaths.LocalDir, "lock-image.jpg");

    public static LocalState Load() => JsonFile.Load<LocalState>(FilePath);

    public void Save()
    {
        try { JsonFile.Save(FilePath, this); }
        catch (Exception ex) { Log.Error("Saving state failed", ex); }
    }

    public bool IsPaired(string teacher) => PairedTeachers.Contains(teacher, StringComparer.OrdinalIgnoreCase);

    public void MarkPaired(string teacher)
    {
        if (IsPaired(teacher)) return;
        PairedTeachers.Add(teacher);
        Save();
    }
}
