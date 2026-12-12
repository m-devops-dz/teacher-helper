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
    string? _newImagePath, _previousPassword;
    bool _removeImage;

    public SettingsWindow(TeacherController controller)
    {
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 20); // 1366×768 screens
        _ctl = controller;
        _s = controller.Settings;

        LockText.Text = _s.LockText;
        L.FollowText(LockText); // the teacher's own words: their direction
        LockFontSize.Value = _s.LockFontSize;
        LockText.TextChanged += (_, _) => PreviewText.Text = LockText.Text;
        PreviewText.Text = _s.LockText;
        ShowPreview(File.Exists(TeacherSettings.LockImagePath) ? TeacherSettings.LockImagePath : null);

        Quality.ItemsSource = TeacherSettings.Presets;
        Quality.SelectedItem = _s.Preset;
        Quality.SelectionChanged += (_, _) => UpdateBitrateUi();
        Fps.ItemsSource = new object[] { L.T("حسب الجودة") }.Concat(TeacherSettings.FpsChoices.Cast<object>()).ToList();
        Fps.SelectedItem = _s.Fps is int fps && TeacherSettings.FpsChoices.Contains(fps) ? fps : L.T("حسب الجودة");
        Multicast.IsChecked = _s.Multicast;
        ShareRdp.IsChecked = _s.ShareMethod == TeacherSettings.ShareRdp;
        ShareVideo.IsChecked = ShareRdp.IsChecked != true;
        SeparateCursor.IsChecked = _s.SeparateCursor;
        ShowClicks.IsChecked = _s.ShowClicks;
        CustomBitrate.IsChecked = _s.BitrateKbps is int b && b > 0;
        BitrateKbps.Value = _s.BitrateKbps is int kb && kb > 0 ? Math.Max(200, Math.Min(4000, kb)) : _s.Preset.BitrateKbps;
        Rdp8BitColor.IsChecked = _s.Rdp8BitColor;
        UpdateBitrateUi();
        Multicast.Checked += Multicast_Checked;
        Thumbnails.IsChecked = _s.Thumbnails;
        ThumbSeconds.ItemsSource = new[] { 2, 3, 5, 10, 20 };
        ThumbSeconds.SelectedItem = new[] { 2, 3, 5, 10, 20 }.Contains(_s.ThumbnailSeconds) ? _s.ThumbnailSeconds : 3;

        AlwaysClose.Text = string.Join(Environment.NewLine, _s.AlwaysClose);
        ProtectedApps.Text = string.Join(Environment.NewLine, _s.ProtectedApps);
        LockAfterClean.IsChecked = _s.LockAfterClean;

        BlockCtrlAltDel.IsChecked = _s.BlockCtrlAltDel;
        DisableTaskManager.IsChecked = _s.DisableTaskManager;
        HideNetworkIcon.IsChecked = _s.HideNetworkIcon;
        KeepAwake.IsChecked = _s.KeepAwake;
        KeyboardsFrArOnly.IsChecked = _s.KeyboardsFrArOnly;
        KeyboardsAddFrAr.IsChecked = _s.KeyboardsAddFrAr;
        ShowViewNotice.IsChecked = _s.ShowViewNotice;
        WakeOnStart.IsChecked = _s.WakeOnStart;
        IdleMinutes.ItemsSource = TeacherSettings.IdleChoices;
        IdleMinutes.SelectedItem = TeacherSettings.IdleChoices.Contains(_s.IdleMinutes) ? _s.IdleMinutes : 3;
        UpdateWifiButton();

        AllowStudentFiles.IsChecked = _s.AllowStudentFiles;
        StudentFilesFolder.Text = _s.StudentFilesFolder;
        var maxChoices = new object[] { 25, 50, 100, 250, 500, 1024, L.T("بدون حد") };
        StudentFilesMaxMb.ItemsSource = maxChoices;
        StudentFilesMaxMb.SelectedItem = _s.StudentFilesMaxMb <= 0 ? (object)L.T("بدون حد")
            : new[] { 25, 50, 100, 250, 500, 1024 }.Contains(_s.StudentFilesMaxMb) ? _s.StudentFilesMaxMb : 100;

        ClassPassword.Text = _s.ClassPassword;
        _previousPassword = _s.ClassPassword;
        TeacherName.Text = _s.TeacherName;

        StartWithWindows.IsChecked = Autostart.IsEnabled;
        LanguageChoice.ItemsSource = L.Languages;
        LanguageChoice.SelectedIndex = Math.Max(0, Array.FindIndex(L.Languages, l => l.Code == L.Lang));

        AddonDeepFreeze.IsChecked = _s.AddonDeepFreeze;
        AddonFreez.IsChecked = _s.AddonFreez;
        AddonKeyboards.IsChecked = _s.AddonKeyboards;
        AddonResolution.IsChecked = _s.AddonResolution;
        AddonWake.IsChecked = _s.AddonWake;
        Addon_Changed(this, new RoutedEventArgs());

        Sections.SelectedIndex = Math.Max(0, Math.Min(Sections.Items.Count - 1, _lastSection));
    }

    /// <summary>The section shown last time the window was open (this session).</summary>
    static int _lastSection;

    void Sections_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (Sections.SelectedItem is not System.Windows.Controls.ListBoxItem selected) return;
        _lastSection = Sections.SelectedIndex;
        foreach (System.Windows.Controls.ListBoxItem item in Sections.Items)
            if (FindName((string)item.Tag) is FrameworkElement page)
                page.Visibility = item == selected ? Visibility.Visible : Visibility.Collapsed;
        PageScroll.ScrollToTop();
    }

    /// <summary>An add-on's options are only editable while it is on.</summary>
    void Addon_Changed(object sender, RoutedEventArgs e)
    {
        if (KeyboardsOptions is null || WakeOptions is null) return;
        KeyboardsOptions.IsEnabled = AddonKeyboards.IsChecked == true;
        WakeOptions.IsEnabled = AddonWake.IsChecked == true;
    }

    /// <summary>The class password or the teacher name changed: the program restarts to use them.</summary>
    public bool NeedsRestart { get; private set; }

    void UpdateWifiButton() =>
        WifiButton.Content = _s.AllowedSsids.Count == 0
            ? L.T("شبكات الواي فاي المسموحة (غير مفعّل)...")
            : L.T("شبكات الواي فاي المسموحة: {0}...", string.Join(L.T("، "), _s.AllowedSsids));

    void BrowseStudentFiles_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = L.T("مجلد حفظ ملفات التلاميذ") };
        if (Directory.Exists(_s.EffectiveStudentFilesFolder)) dlg.SelectedPath = _s.EffectiveStudentFilesFolder;
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            StudentFilesFolder.Text = dlg.SelectedPath;
    }

    void Wifi_Click(object sender, RoutedEventArgs e)
    {
        WifiDialog.Open(this, _ctl);
        HideNetworkIcon.IsChecked = _s.HideNetworkIcon;
        UpdateWifiButton();
    }

    // ---- teacher key (administrator actions on standard accounts)

    void SaveClassFile_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = L.T("المجلد الذي فيه مثبّت التلميذ (مفتاح USB مثلاً)") };
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        try
        {
            var password = ClassPassword.Text.Trim();
            var path = Path.Combine(dlg.SelectedPath, "class.json");
            TeacherKey.WriteClassFile(path, password.Length > 0 ? password : _s.ClassPassword ?? Defaults.ClassPassword, ClassFile.Load().TeacherHost, L.Lang);
            Dialogs.Info(L.T("حُفظ الملف:\n") + path + L.T("\n\nثبّت برنامج التلميذ من هذا المجلد على كل حاسوب (مرة واحدة)."));
        }
        catch (Exception ex)
        {
            Log.Error("Writing class.json failed", ex);
            Dialogs.Warn(L.T("تعذر حفظ الملف: ") + ex.Message);
        }
    }

    void ExportKey_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { FileName = "teacher-key-backup.txt", Filter = L.T("نسخة مفتاح الأستاذ|*.txt") };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            TeacherKey.Export(dlg.FileName);
            Dialogs.Info(L.T("حُفظت النسخة الاحتياطية. احتفظ بها في مكان آمن بعيداً عن التلاميذ."));
        }
        catch (Exception ex)
        {
            Log.Error("Exporting the teacher key failed", ex);
            Dialogs.Warn(L.T("تعذر حفظ النسخة: ") + ex.Message);
        }
    }

    void ImportKey_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = L.T("نسخة مفتاح الأستاذ|*.txt|كل الملفات|*.*") };
        if (dlg.ShowDialog(this) != true) return;
        if (!Dialogs.Confirm(L.T("سيُستبدل مفتاح هذا الحاسوب بالمفتاح المحفوظ في النسخة.\nالحواسيب التي ثُبِّتت بالمفتاح الحالي لن تقبل أوامر المسؤول بعد ذلك.\n\nهل تريد المتابعة؟"))) return;
        try
        {
            TeacherKey.Import(dlg.FileName);
            Dialogs.Info(L.T("تم استرجاع المفتاح."));
        }
        catch (Exception ex)
        {
            Log.Error("Importing the teacher key failed", ex);
            Dialogs.Warn(L.T("هذا الملف ليس نسخة من مفتاح الأستاذ."));
        }
    }

    void Multicast_Checked(object sender, RoutedEventArgs e)
    {
        if (!Dialogs.Confirm(L.T("تنبيه: على أغلب شبكات الويفي يُرسَل البث الجماعي (Multicast) ببطء شديد، فتصبح شاشتك المعروضة عند التلاميذ متقطعة أو متجمدة وغير قابلة للاستعمال.\n\nفعّله فقط إذا كانت الحواسيب موصولة بالكابل، أو إذا أظهر «اختبار الشبكة 1» سرعة كافية عند كل الحواسيب.\n\nهل تريد تفعيل الإرسال الجماعي رغم ذلك؟")))
            Multicast.IsChecked = false;
    }

    void LockFontSize_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (FontSizeLabel is not null) FontSizeLabel.Text = ((int)e.NewValue).ToString();
    }

    void CustomBitrate_Changed(object sender, RoutedEventArgs e) => UpdateBitrateUi();

    void BitrateKbps_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateBitrateUi();

    void UpdateBitrateUi()
    {
        if (BitrateKbps is null || BitrateLabel is null || CustomBitrate is null) return;
        bool custom = CustomBitrate.IsChecked == true;
        BitrateKbps.IsEnabled = custom;
        if (!custom && Quality.SelectedItem is StreamPreset p)
            BitrateKbps.Value = p.BitrateKbps;
        int kbps = (int)BitrateKbps.Value;
        BitrateLabel.Text = custom ? L.T("{0} ك.بت/ث ({1:0.0})", kbps, kbps / 1000.0) : L.T("حسب الجودة ({0})", kbps);
    }

    void ChooseImage_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = L.T("صور|*.jpg;*.jpeg;*.png;*.bmp") };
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
        var password = ClassPassword.Text.Trim();
        if (password != (_s.ClassPassword ?? "") && password.Length > 3 &&
            !Dialogs.Confirm(L.T("كلمة سر القسم أطول من 3 أحرف.\nستحتاج إلى كتابتها على كل حاسوب لإلغاء تثبيت برنامج التلميذ (إلا بالأمر /uninstall مع class.json أو password.txt بجانب المثبّت).\n\nهل تريد حفظها رغم ذلك؟")))
            return;
        bool needsRestart = password != (_s.ClassPassword ?? "") || TeacherName.Text.Trim() != _s.TeacherName;
        bool languageChanged = false;

        _s.LockText = string.IsNullOrWhiteSpace(LockText.Text) ? L.T("تابع مع الأستاذ") : LockText.Text.Trim();
        _s.LockFontSize = LockFontSize.Value;
        _s.StreamQuality = (Quality.SelectedItem as StreamPreset)?.Key ?? "medium";
        _s.Fps = Fps.SelectedItem as int?;
        _s.BitrateKbps = CustomBitrate.IsChecked == true ? (int)BitrateKbps.Value : null;
        _s.Rdp8BitColor = Rdp8BitColor.IsChecked == true;
        _s.Multicast = Multicast.IsChecked == true;
        _s.ShareMethod = ShareRdp.IsChecked == true ? TeacherSettings.ShareRdp : TeacherSettings.ShareVideo;
        _s.SeparateCursor = SeparateCursor.IsChecked == true;
        _s.ShowClicks = ShowClicks.IsChecked == true;
        bool thumbsChanged = _s.Thumbnails != (Thumbnails.IsChecked == true) || _s.ThumbnailSeconds != (int)ThumbSeconds.SelectedItem;
        _s.Thumbnails = Thumbnails.IsChecked == true;
        _s.ThumbnailSeconds = (int)ThumbSeconds.SelectedItem;
        _s.AlwaysClose = Lines(AlwaysClose.Text);
        _s.ProtectedApps = Lines(ProtectedApps.Text);
        _s.LockAfterClean = LockAfterClean.IsChecked == true;
        bool restrictionsChanged = _s.BlockCtrlAltDel != (BlockCtrlAltDel.IsChecked == true)
            || _s.DisableTaskManager != (DisableTaskManager.IsChecked == true)
            || _s.HideNetworkIcon != (HideNetworkIcon.IsChecked == true)
            || _s.KeepAwake != (KeepAwake.IsChecked == true)
            || _s.KeyboardsFrArOnly != (KeyboardsFrArOnly.IsChecked == true)
            || _s.KeyboardsAddFrAr != (KeyboardsAddFrAr.IsChecked == true)
            || _s.AddonKeyboards != (AddonKeyboards.IsChecked == true)
            || _s.AddonResolution != (AddonResolution.IsChecked == true);
        _s.BlockCtrlAltDel = BlockCtrlAltDel.IsChecked == true;
        _s.DisableTaskManager = DisableTaskManager.IsChecked == true;
        _s.HideNetworkIcon = HideNetworkIcon.IsChecked == true;
        _s.KeepAwake = KeepAwake.IsChecked == true;
        _s.KeyboardsFrArOnly = KeyboardsFrArOnly.IsChecked == true;
        _s.KeyboardsAddFrAr = KeyboardsAddFrAr.IsChecked == true;
        _s.AddonKeyboards = AddonKeyboards.IsChecked == true;
        _s.AddonDeepFreeze = AddonDeepFreeze.IsChecked == true;
        _s.AddonFreez = AddonFreez.IsChecked == true;
        _s.AddonResolution = AddonResolution.IsChecked == true;
        _s.AddonWake = AddonWake.IsChecked == true;
        _s.ShowViewNotice = ShowViewNotice.IsChecked == true;
        _s.WakeOnStart = WakeOnStart.IsChecked == true;
        bool idleChanged = _s.IdleMinutes != (int)IdleMinutes.SelectedItem;
        _s.IdleMinutes = (int)IdleMinutes.SelectedItem;
        _s.AllowStudentFiles = AllowStudentFiles.IsChecked == true;
        _s.StudentFilesFolder = StudentFilesFolder.Text.Trim();
        _s.StudentFilesMaxMb = StudentFilesMaxMb.SelectedItem is int mb ? mb : 0;
        _s.ClassPassword = ClassPassword.Text.Trim();
        _s.TeacherName = string.IsNullOrWhiteSpace(TeacherName.Text) ? Environment.MachineName : TeacherName.Text.Trim();
        Autostart.Set(StartWithWindows.IsChecked == true);
        if (LanguageChoice.SelectedItem is LanguageInfo language && language.Code != L.Lang)
        {
            _s.Language = language.Code;
            languageChanged = true;
        }

        try
        {
            if (_newImagePath is not null) SaveLockImage(_newImagePath);
            else if (_removeImage && File.Exists(TeacherSettings.LockImagePath)) File.Delete(TeacherSettings.LockImagePath);
            _ctl.LoadLockImage();
        }
        catch (Exception ex)
        {
            Log.Error("Saving lock image failed", ex);
            Dialogs.Warn(L.T("تعذر حفظ صورة الخلفية: ") + ex.Message);
        }

        _s.Save();
        if (thumbsChanged) _ctl.ApplyThumbnails();
        if (restrictionsChanged) _ctl.ApplyRestrictions();
        if (idleChanged) _ctl.ApplyIdleThreshold();
        if (languageChanged && !needsRestart)
        {
            // Told in the new language: that is what the program will speak after the restart.
            L.Set(_s.Language);
            Dialogs.Info(L.T("سيُعاد تشغيل البرنامج الآن لتطبيق اللغة الجديدة. تتغير لغة حواسيب التلاميذ عند اتصالها."));
            NeedsRestart = true;
        }
        else if (needsRestart)
        {
            Dialogs.Info(L.T("سيُعاد تشغيل البرنامج الآن لتطبيق كلمة سر القسم أو اسم الحاسوب الجديد.") +
                         (password != (_previousPassword ?? "") ? L.T("\n\nالحواسيب التي ما زالت بكلمة السر القديمة لن تتصل حتى تُغيَّر عندها أيضاً.") : ""));
            NeedsRestart = true;
        }
        DialogResult = true;
    }

    static List<string> Lines(string text) =>
        text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Re-encodes the picture as a ≤1920px JPEG so it travels quickly to 15 PCs over Wi-Fi.</summary>
    static void SaveLockImage(string source)
    {
        var img = Load(source, MaxImageWidth) ?? throw new InvalidDataException(L.T("الصورة غير صالحة"));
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
