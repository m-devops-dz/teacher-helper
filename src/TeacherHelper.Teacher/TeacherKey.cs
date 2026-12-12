using System.Security.Cryptography;
using System.Text;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>
/// The teacher's own key: it signs the administrator actions (program update, administrator command) for student
/// PCs whose account is a standard user. The private half never leaves this PC (%AppData%\TeacherHelper\
/// teacher-key.dat, readable by this Windows account only); the public half travels in class.json and the student
/// installer stores it on each PC. Made the first time it is needed.
/// </summary>
static class TeacherKey
{
    const string ClassKeyName = "AdminKey";
    static readonly object Gate = new();
    static string? _private, _public;

    static string FilePath => Path.Combine(AppPaths.RoamingDir, "teacher-key.dat");

    public static string Public
    {
        get
        {
            Ensure();
            return _public!;
        }
    }

    /// <summary>Compared with <see cref="HelloPayload.AdminKeyId"/>.</summary>
    public static string Id => Crypto.KeyId(Public);

    public static void Sign(AdminRequest request)
    {
        Ensure();
        request.Signature = Crypto.Sign(_private!, request.SignedText());
    }

    static void Ensure()
    {
        lock (Gate)
        {
            if (_private is not null) return;
            // The installer's helper and the program itself may both start on a first install.
            using var mutex = new Mutex(false, @"Local\TeacherHelper.TeacherKey");
            try { mutex.WaitOne(TimeSpan.FromSeconds(10)); }
            catch (AbandonedMutexException) { }
            try
            {
                if (File.Exists(FilePath))
                {
                    try
                    {
                        var key = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(FilePath), null, DataProtectionScope.CurrentUser));
                        _public = Crypto.PublicKeyOf(key);
                        _private = key;
                        return;
                    }
                    catch (Exception ex)
                    {
                        // Copied from another PC or account: kept aside, the backup made in the settings can bring it back.
                        Log.Error("The teacher key cannot be read; a new one is made", ex);
                        var aside = FilePath + ".unreadable";
                        if (File.Exists(aside)) File.Delete(aside);
                        File.Move(FilePath, aside);
                    }
                }
                var created = Crypto.NewKeyPair(out var pub);
                Store(created);
                _private = created;
                _public = pub;
                Log.Info($"Teacher key {Crypto.KeyId(pub)} created");
            }
            finally
            {
                mutex.ReleaseMutex();
            }
        }
    }

    static void Store(string privateKey)
    {
        Directory.CreateDirectory(AppPaths.RoamingDir);
        File.WriteAllBytes(FilePath, ProtectedData.Protect(Encoding.UTF8.GetBytes(privateKey), null, DataProtectionScope.CurrentUser));
    }

    /// <summary>Backup for a new teacher PC or a reinstalled Windows: whoever has this file can sign like the teacher.</summary>
    public static void Export(string path)
    {
        Ensure();
        File.WriteAllText(path, _private!);
    }

    /// <summary>Throws when the file is not a key backup.</summary>
    public static void Import(string path)
    {
        var key = File.ReadAllText(path).Trim();
        var pub = Crypto.PublicKeyOf(key);
        lock (Gate)
        {
            Store(key);
            _private = key;
            _public = pub;
        }
        Log.Info($"Teacher key {Crypto.KeyId(pub)} restored from a backup");
    }

    /// <summary>
    /// class.json for the student installers: the class password, the fixed teacher address if any, the language the
    /// student setups give the PCs (1.3.69+), the public key.
    /// </summary>
    public static void WriteClassFile(string path, string password, string? teacherHost, string? language)
    {
        var parts = new List<string> { Pair("ClassPassword", password) };
        if (!string.IsNullOrWhiteSpace(teacherHost)) parts.Add(Pair("TeacherHost", teacherHost!.Trim()));
        if (L.Normalize(language) is { Length: > 0 } lang) parts.Add(Pair("Language", lang));
        parts.Add(Pair(ClassKeyName, Public));
        // One flat line, the only form the installers read.
        File.WriteAllText(path, "{ " + string.Join(", ", parts) + " }\r\n", new UTF8Encoding(false));
    }

    /// <summary>
    /// Adds the public key to the class.json the teacher installer just wrote next to itself, and to the one of the
    /// package's other folder ("windows7" next to it, or the folder above), so every student setup finds it.
    /// </summary>
    public static void AddToClassFiles(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
        var others = new[] { Path.Combine(dir, "windows7", "class.json"), Path.Combine(Path.GetDirectoryName(dir) ?? dir, "class.json") };
        foreach (var file in new[] { path }.Concat(others).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (!File.Exists(file)) continue;
                var values = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(file));
                if (values is null || !values.TryGetValue("ClassPassword", out var password) || password is not string p) continue;
                WriteClassFile(file, p, values.TryGetValue("TeacherHost", out var host) ? host as string : null,
                    values.TryGetValue("Language", out var language) ? language as string : null);
                Log.Info($"Teacher key added to {file}");
            }
            catch (Exception ex)
            {
                Log.Error($"Could not add the teacher key to {file}", ex); // a read-only stick: the settings can write it elsewhere
            }
        }
    }

    static string Pair(string name, string value) => $"\"{name}\": \"{value.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"";
}
