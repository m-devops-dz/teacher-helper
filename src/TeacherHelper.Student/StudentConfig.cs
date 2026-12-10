using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>Optional machine-wide tuning, %ProgramData%\TeacherHelper\student.json (all fields optional).</summary>
public sealed class StudentConfig
{
    /// <summary>Full path to ffplay.exe; empty = next to the student program.</summary>
    public string? FfplayPath { get; set; }

    /// <summary>Extra command-line arguments for ffplay.</summary>
    public List<string> FfplayExtraArgs { get; set; } = new();

    /// <summary>Unlock and stop viewing when the teacher has been unreachable this long. 0 = never.</summary>
    public int AutoUnlockMinutes { get; set; } = 5;

    public static string FilePath => Path.Combine(AppPaths.MachineDir, "student.json");

    public static StudentConfig Load() => JsonFile.Load<StudentConfig>(FilePath);
}

/// <summary>Per-user state the agent remembers between runs, %LocalAppData%\TeacherHelper\state.json.</summary>
public sealed class LocalState
{
    public string? LockImageHash { get; set; }

    /// <summary>Last restrictions received from the teacher, applied again at logon before the teacher is found.</summary>
    public RestrictionsPayload Restrictions { get; set; } = new();

    /// <summary>Screen resolution the teacher asked to keep (null: none).</summary>
    public ResolutionPayload? KeptResolution { get; set; }

    public static string FilePath => Path.Combine(AppPaths.LocalDir, "state.json");
    public static string LockImagePath => Path.Combine(AppPaths.LocalDir, "lock-image.jpg");

    public static LocalState Load() => JsonFile.Load<LocalState>(FilePath);

    public void Save()
    {
        try { JsonFile.Save(FilePath, this); }
        catch (Exception ex) { Log.Error("Saving state failed", ex); }
    }
}
