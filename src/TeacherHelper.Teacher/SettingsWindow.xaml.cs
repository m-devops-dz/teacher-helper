using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

public partial class SettingsWindow : Window
{
    const int MaxImageWidth = 1920;

    readonly TeacherController _ctl;
    readonly TeacherSettings _s;
    string? _newImagePath;
    bool _removeImage;

    public SettingsWindow(TeacherController controller)
    {
        InitializeComponent();
        _ctl = controller;
        _s = controller.Settings;

        LockText.Text = _s.LockText;
        LockFontSize.Value = _s.LockFontSize;
        LockText.TextChanged += (_, _) => PreviewText.Text = LockText.Text;
        PreviewText.Text = _s.LockText;
        ShowPreview(File.Exists(TeacherSettings.LockImagePath) ? TeacherSettings.LockImagePath : null);

        Quality.ItemsSource = TeacherSettings.Presets;
        Quality.SelectedItem = _s.Preset;
        StreamApp.Text = _s.StreamApp;

        AlwaysClose.Text = string.Join(Environment.NewLine, _s.AlwaysClose);
        ProtectedApps.Text = string.Join(Environment.NewLine, _s.ProtectedApps);
        LockAfterClean.IsChecked = _s.LockAfterClean;

        ClassPassword.Text = _s.ClassPassword;
        TeacherName.Text = _s.TeacherName;

        SunshineUrl.Text = _s.SunshineUrl;
        SunshineUser.Text = _s.SunshineUser;
        SunshinePassword.Password = _s.SunshinePassword ?? "";

        StartWithWindows.IsChecked = Autostart.IsEnabled;
    }

    void LockFontSize_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (FontSizeLabel is not null) FontSizeLabel.Text = ((int)e.NewValue).ToString();
    }

    void ChooseImage_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "صور|*.jpg;*.jpeg;*.png;*.bmp" };
        if (dlg.ShowDialog(this) != true) return;
        _newImagePath = dlg.FileName;
        _removeImage = false;
        ShowPreview(_newImagePath);
    }

    void RemoveImage_Click(object sender, RoutedEventArgs e)
    {
        _newImagePath = null;
        _removeImage = true;
        ShowPreview(null);
    }

    void ShowPreview(string? path) => ImagePreview.Source = path is null ? null : Load(path, 512);

    void OpenSunshine_Click(object sender, RoutedEventArgs e) => Sunshine.OpenWebUi(_s);

    void Save_Click(object sender, RoutedEventArgs e)
    {
        bool needsRestart = ClassPassword.Text.Trim() != (_s.ClassPassword ?? "") || TeacherName.Text.Trim() != _s.TeacherName;

        _s.LockText = string.IsNullOrWhiteSpace(LockText.Text) ? "تابع مع الأستاذ" : LockText.Text.Trim();
        _s.LockFontSize = LockFontSize.Value;
        _s.StreamQuality = (Quality.SelectedItem as StreamPreset)?.Key ?? "medium";
        _s.StreamApp = string.IsNullOrWhiteSpace(StreamApp.Text) ? Defaults.StreamApp : StreamApp.Text.Trim();
        _s.AlwaysClose = Lines(AlwaysClose.Text);
        _s.ProtectedApps = Lines(ProtectedApps.Text);
        _s.LockAfterClean = LockAfterClean.IsChecked == true;
        _s.ClassPassword = ClassPassword.Text.Trim();
        _s.TeacherName = string.IsNullOrWhiteSpace(TeacherName.Text) ? Environment.MachineName : TeacherName.Text.Trim();
        _s.SunshineUrl = SunshineUrl.Text.Trim();
        _s.SunshineUser = SunshineUser.Text.Trim();
        _s.SunshinePassword = SunshinePassword.Password;
        Autostart.Set(StartWithWindows.IsChecked == true);

        try
        {
            if (_newImagePath is not null) SaveLockImage(_newImagePath);
            else if (_removeImage && File.Exists(TeacherSettings.LockImagePath)) File.Delete(TeacherSettings.LockImagePath);
            _ctl.LoadLockImage();
        }
        catch (Exception ex)
        {
            Log.Error("Saving lock image failed", ex);
            Dialogs.Warn("تعذر حفظ صورة الخلفية: " + ex.Message);
        }

        _s.Save();
        if (needsRestart) Dialogs.Info("أعد تشغيل البرنامج لتطبيق كلمة سر القسم أو اسم الحاسوب الجديد.");
        DialogResult = true;
    }

    static List<string> Lines(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Re-encodes the picture as a ≤1920px JPEG so it travels quickly to 15 PCs over Wi-Fi.</summary>
    static void SaveLockImage(string source)
    {
        var img = Load(source, MaxImageWidth) ?? throw new InvalidDataException("الصورة غير صالحة");
        var encoder = new JpegBitmapEncoder { QualityLevel = 85 };
        encoder.Frames.Add(BitmapFrame.Create(img));
        Directory.CreateDirectory(Path.GetDirectoryName(TeacherSettings.LockImagePath)!);
        using var fs = File.Create(TeacherSettings.LockImagePath);
        encoder.Save(fs);
    }

    static BitmapImage? Load(string path, int maxWidth)
    {
        try
        {
            var probe = BitmapFrame.Create(new Uri(path), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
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
