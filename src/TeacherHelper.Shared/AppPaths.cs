namespace TeacherHelper.Shared;

public static class AppPaths
{
    /// <summary>Machine-wide settings written by the installers (class password, fixed teacher IP...).</summary>
    public static string MachineDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "TeacherHelper");

    /// <summary>Per-user data (logs, cached lock image, pairing state).</summary>
    public static string LocalDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TeacherHelper");

    /// <summary>Teacher settings follow the teacher's Windows account.</summary>
    public static string RoamingDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TeacherHelper");

    public static string ClassFile => Path.Combine(MachineDir, "class.json");
}

/// <summary>Written by both installers: the password shared by the teacher PC and all student PCs.</summary>
public sealed class ClassFile
{
    public string ClassPassword { get; set; } = Defaults.ClassPassword;

    /// <summary>Optional fixed teacher IP / host name, for networks where broadcast is blocked.</summary>
    public string? TeacherHost { get; set; }
    public static ClassFile Load() => JsonFile.Load<ClassFile>(AppPaths.ClassFile);

    public void Save() => JsonFile.Save(AppPaths.ClassFile, this);
}
