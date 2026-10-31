using System.Globalization;

namespace TeacherHelper.Shared;

/// <summary>Tiny file logger; the log is the first thing to look at when a PC misbehaves in class.</summary>
public static class Log
{
    const long MaxSize = 1024 * 1024;
    static readonly object Gate = new();
    static string? _path;

    public static void Init(string path)
    {
        _path = path;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path) && new FileInfo(path).Length > MaxSize)
            {
                File.Delete(path + ".old");
                File.Move(path, path + ".old");
            }
        }
        catch { }
    }

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex is null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}");

    static void Write(string level, string message)
    {
        if (_path is null) return;
        lock (Gate)
        {
            // Invariant culture: on Arabic Windows the default calendar can be Hijri.
            var time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            try { File.AppendAllText(_path, $"{time} [{level}] {message}{Environment.NewLine}"); }
            catch { }
        }
    }
}
