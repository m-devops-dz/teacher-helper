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
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 20); // 1366×768 screens
        _ctl = controller;
        _s = controller.Settings;

        LockText.Text = _s.LockText;
        LockFontSize.Value = _s.LockFontSize;
        LockText.TextChanged += (_, _) => PreviewText.Text = LockText.Text;
        PreviewText.Text = _s.LockText;
        ShowPreview(File.Exists(TeacherSettings.LockImagePath) ? TeacherSettings.LockImagePath : null);

        Quality.ItemsSource = TeacherSettings.Presets;
        Quality.SelectedItem = _s.Preset;
        Multicast.IsChecked = _s.Multicast;
        Thumbnails.IsChecked = _s.Thumbnails;
        ThumbSeconds.ItemsSource = new[] { 2, 3, 5, 10, 20 };
        ThumbSeconds.SelectedItem = new[] { 2, 3, 5, 10, 20 }.Contains(_s.ThumbnailSeconds) ? _s.ThumbnailSeconds : 3;

        AlwaysClose.Text = string.Join(Environment.NewLine, _s.AlwaysClose);
        ProtectedApps.Text = string.Join(Environment.NewLine, _s.ProtectedApps);
        LockAfterClean.IsChecked = _s.LockAfterClean;

        ClassPassword.Text = _s.ClassPassword;
        TeacherName.Text = _s.TeacherName;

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

    void Save_Click(object sender, RoutedEventArgs e)
    {
        bool needsRestart = ClassPassword.Text.Trim() != (_s.ClassPassword ?? "") || TeacherName.Text.Trim() != _s.TeacherName;

        _s.LockText = string.IsNullOrWhiteSpace(LockText.Text) ? "تابع مع الأستاذ" : LockText.Text.Trim();
        _s.LockFontSize = LockFontSize.Value;
        _s.StreamQuality = (Quality.SelectedItem as StreamPreset)?.Key ?? "medium";
        _s.Multicast = Multicast.IsChecked == true;
        bool thumbsChanged = _s.Thumbnails != (Thumbnails.IsChecked == true) || _s.ThumbnailSeconds != (int)ThumbSeconds.SelectedItem;
        _s.Thumbnails = Thumbnails.IsChecked == true;
        _s.ThumbnailSeconds = (int)ThumbSeconds.SelectedItem;
        _s.AlwaysClose = Lines(AlwaysClose.Text);
        _s.ProtectedApps = Lines(ProtectedApps.Text);
        _s.LockAfterClean = LockAfterClean.IsChecked == true;
        _s.ClassPassword = ClassPassword.Text.Trim();
        _s.TeacherName = string.IsNullOrWhiteSpace(TeacherName.Text) ? Environment.MachineName : TeacherName.Text.Trim();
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
        if (thumbsChanged) _ctl.ApplyThumbnails();
        if (needsRestart) Dialogs.Info("أعد تشغيل البرنامج لتطبيق كلمة سر القسم أو اسم الحاسوب الجديد.");
        DialogResult = true;
    }

    static List<string> Lines(string text) =>
        text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0)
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
