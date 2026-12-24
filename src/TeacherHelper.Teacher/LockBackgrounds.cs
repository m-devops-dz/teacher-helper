using System.Windows;
using System.Windows.Media.Imaging;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>
/// The lock screen's background: none (blue), one of the pictures shipped inside the program (assets\lock, drawn by
/// tools\lock-backgrounds\make.py) or the teacher's own. The one in use is always <see cref="TeacherSettings.LockImagePath"/>;
/// the teacher's own picture is also kept beside it, so that trying a shipped one does not lose it.
/// </summary>
static class LockBackgrounds
{
    public const string None = "", Mine = "mine";

    const int MaxImageWidth = 1920;

    static string MinePath => Path.Combine(AppPaths.RoamingDir, "lock-image-mine.jpg");

    /// <summary>File names in assets\lock, in the order shown.</summary>
    public static readonly string[] Shipped = { "blackboard", "notebook", "books", "computer", "mountains", "desert", "night", "pattern" };

    public static string Name(string id) => id switch
    {
        "blackboard" => L.T("سبورة"),
        "notebook" => L.T("كراس وقلم"),
        "books" => L.T("مكتبة"),
        "computer" => L.T("إعلام آلي"),
        "mountains" => L.T("جبال"),
        "desert" => L.T("صحراء ونخيل"),
        "night" => L.T("ليل ونجوم"),
        "pattern" => L.T("زخرفة"),
        Mine => L.T("صورتي"),
        _ => L.T("بدون صورة (أزرق)"),
    };

    /// <summary>The choices to show: none, the shipped pictures, then the teacher's own if there is one.</summary>
    public static List<string> Choices()
    {
        var list = new List<string> { None };
        list.AddRange(Shipped);
        if (File.Exists(MinePath) || Current() == Mine) list.Add(Mine);
        return list;
    }

    /// <summary>What the lock screen shows now.</summary>
    public static string Current()
    {
        try
        {
            if (!File.Exists(TeacherSettings.LockImagePath)) return None;
            var bytes = File.ReadAllBytes(TeacherSettings.LockImagePath);
            foreach (var id in Shipped)
                if (Bytes(id).SequenceEqual(bytes)) return id;
        }
        catch (Exception ex) { Log.Error("Reading the lock picture failed", ex); }
        return Mine;
    }

    /// <summary>The picture of a choice, at most this wide; null = none (or not readable).</summary>
    public static BitmapSource? Picture(string id, int maxWidth)
    {
        if (id == None) return null;
        if (id == Mine) return Load(File.Exists(MinePath) ? MinePath : TeacherSettings.LockImagePath, maxWidth);
        using var stream = Open(id);
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = stream;
        img.DecodePixelWidth = maxWidth;
        img.EndInit();
        img.Freeze();
        return img;
    }

    /// <summary>Makes it the lock screen's background (the students get it from <see cref="TeacherController.LoadLockImage"/>).</summary>
    public static void Use(string id)
    {
        // A picture chosen before 1.3.80 is only there: keep it as the teacher's own.
        if (!File.Exists(MinePath) && Current() == Mine) File.Copy(TeacherSettings.LockImagePath, MinePath);
        if (id == None) File.Delete(TeacherSettings.LockImagePath);
        else if (id == Mine) File.Copy(MinePath, TeacherSettings.LockImagePath, true);
        else File.WriteAllBytes(TeacherSettings.LockImagePath, Bytes(id));
    }

    /// <summary>The teacher's own picture, re-encoded as a ≤1920px JPEG so it travels quickly to 15 PCs over Wi-Fi.</summary>
    public static void UseFile(string source)
    {
        var img = Load(source, MaxImageWidth) ?? throw new InvalidDataException(L.T("الصورة غير صالحة"));
        var encoder = new JpegBitmapEncoder { QualityLevel = 85 };
        encoder.Frames.Add(BitmapFrame.Create(img));
        Directory.CreateDirectory(AppPaths.RoamingDir);
        using (var fs = File.Create(MinePath)) encoder.Save(fs);
        File.Copy(MinePath, TeacherSettings.LockImagePath, true);
    }

    static Stream Open(string id) =>
        Application.GetResourceStream(new Uri($"pack://application:,,,/TeacherHelper.Teacher;component/lock/{id}.jpg")).Stream;

    static byte[] Bytes(string id)
    {
        using var stream = Open(id);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    public static BitmapImage? Load(string path, int maxWidth)
    {
        try
        {
            var probe = BitmapFrame.Create(new Uri(path), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.CreateOptions = BitmapCreateOptions.IgnoreImageCache; // same path, new content
            img.UriSource = new Uri(path);
            if (probe.PixelWidth > maxWidth) img.DecodePixelWidth = maxWidth;
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch (Exception ex)
        {
            Log.Error($"Image {path} could not be loaded", ex);
            return null;
        }
    }
}
