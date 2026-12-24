using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

public partial class SettingsWindow : Window
{
    readonly TeacherController _ctl;
    readonly TeacherSettings _s;
    string? _previousPassword;

    /// <summary>The background picked in this window (null: unchanged), or the file of a new picture.</summary>
    string? _newBackground, _newImagePath;

    KeyOverlay? _keysPreview;

    string ChosenKeysStyle => KeysFull.IsChecked == true ? TeacherSettings.KeysFull
        : KeysLeft.IsChecked == true ? TeacherSettings.KeysLeft : TeacherSettings.KeysBig;

    void ShowKeysSize() => KeysSizeText.Text = (int)KeysSize.Value + "%";

    /// <summary>The keys as the students will see them, at their real place and size, for two seconds.</summary>
    void PreviewKeys()
    {
        if (KeysNone.IsChecked == true) return;
        _keysPreview ??= new KeyOverlay(_s);
        _keysPreview.Preview(ChosenKeysStyle, (int)KeysSize.Value);
    }

    void PreviewKeys_Click(object sender, RoutedEventArgs e) => PreviewKeys();

    /// <param name="page">Section to open ("PageLock"...); null: the last one.</param>
    public SettingsWindow(TeacherController controller, string? page = null)
    {
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 20); // 1366×768 screens
        _ctl = controller;
        _s = controller.Settings;

        LockText.Text = _s.LockText;
        L.FollowText(LockText); // the teacher's own words: their direction
        LockFontSize.Value = _s.LockFontSize;
        LockText.TextChanged += (_, _) => Preview.Text = LockText.Text;
        Preview.Text = _s.LockText;
        Preview.TextSize = _s.LockFontSize;
        ShowBackgrounds(LockBackgrounds.Current());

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
        (!_s.ShowKeys ? KeysNone : _s.KeysStyle switch
        {
            TeacherSettings.KeysFull => KeysFull,
            TeacherSettings.KeysLeft => KeysLeft,
            _ => KeysBig,
        }).IsChecked = true;
        ShowTyping.IsChecked = _s.ShowTyping;
        KeysSize.Value = _s.KeysSize;
        ShowKeysSize();
        KeysSize.ValueChanged += (_, _) => { ShowKeysSize(); PreviewKeys(); };
        foreach (var choice in new[] { KeysBig, KeysFull, KeysLeft }) choice.Checked += (_, _) => PreviewKeys();
        KeysNone.Checked += (_, _) => _keysPreview?.HideKeys();
        Closed += (_, _) => _keysPreview?.Close();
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
        KeyboardsButton.Content = KeyboardsDialog.ButtonText(_s);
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

        if (page is not null)
            _lastSection = Sections.Items.Cast<System.Windows.Controls.ListBoxItem>().ToList().FindIndex(i => (string)i.Tag == page);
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
        if (Preview is not null) Preview.TextSize = e.NewValue;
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
        if (LockBackgrounds.Load(dlg.FileName, 640) is null)
        {
            Dialogs.Warn(L.T("الصورة غير صالحة"));
            return;
        }
        _newImagePath = dlg.FileName;
        _newBackground = LockBackgrounds.Mine;
        ShowBackgrounds(LockBackgrounds.Mine);
    }

    /// <summary>The pictures to choose from, the chosen one framed, and the preview.</summary>
    void ShowBackgrounds(string chosen)
    {
        Backgrounds.Children.Clear();
        var choices = LockBackgrounds.Choices();
        if (!choices.Contains(chosen)) choices.Add(chosen);
        foreach (var id in choices)
        {
            var picture = id == LockBackgrounds.Mine && _newImagePath is not null ? LockBackgrounds.Load(_newImagePath, 224) : LockBackgrounds.Picture(id, 224);
            var tile = new System.Windows.Controls.Button
            {
                Width = 112, Height = 63, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(0), Cursor = System.Windows.Input.Cursors.Hand,
                BorderThickness = new Thickness(id == chosen ? 3 : 1),
                BorderBrush = id == chosen ? System.Windows.Media.Brushes.DarkOrange : System.Windows.Media.Brushes.Gray,
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x15, 0x56, 0x92)),
                ToolTip = LockBackgrounds.Name(id),
                Content = picture is null
                    ? new System.Windows.Controls.TextBlock { Text = L.T("بدون صورة"), Foreground = System.Windows.Media.Brushes.White }
                    : new System.Windows.Controls.Image { Source = picture, Stretch = System.Windows.Media.Stretch.UniformToFill },
            };
            tile.Click += (_, _) =>
            {
                _newBackground = id;
                ShowBackgrounds(id);
            };
            Backgrounds.Children.Add(tile);
        }
        Preview.Picture = chosen == LockBackgrounds.Mine && _newImagePath is not null
            ? LockBackgrounds.Load(_newImagePath, 640) : LockBackgrounds.Picture(chosen, 640);
    }

    void LockSuggestions_Click(object sender, RoutedEventArgs e)
    {
        var menu = new System.Windows.Controls.ContextMenu { FlowDirection = L.Flow, PlacementTarget = (UIElement)sender, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var text in TeacherSettings.LockSuggestions.Concat(_s.RecentLockTexts).Distinct())
        {
            var item = new System.Windows.Controls.MenuItem { Header = new System.Windows.Controls.TextBlock { Text = text, FlowDirection = L.FlowOf(text) } };
            item.Click += (_, _) => LockText.Text = text;
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    void Keyboards_Click(object sender, RoutedEventArgs e)
    {
        // Ticked in this window but not saved yet: choosing the keyboards turns the add-on on.
        bool was = _s.AddonKeyboards;
        _s.AddonKeyboards = true;
        if (!KeyboardsDialog.Open(this, _ctl)) _s.AddonKeyboards = was;
        KeyboardsButton.Content = KeyboardsDialog.ButtonText(_s);
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        var password = ClassPassword.Text.Trim();
        if (password != (_s.ClassPassword ?? "") && password.Length > 3 &&
            !Dialogs.Confirm(L.T("كلمة سر القسم أطول من 3 أحرف.\nستحتاج إلى كتابتها على كل حاسوب لإلغاء تثبيت برنامج التلميذ (إلا بالأمر /uninstall مع class.json أو password.txt بجانب المثبّت).\n\nهل تريد حفظها رغم ذلك؟")))
            return;
        bool needsRestart = password != (_s.ClassPassword ?? "") || TeacherName.Text.Trim() != _s.TeacherName;
        bool languageChanged = false;

        var oldText = _s.LockText;
        double oldSize = _s.LockFontSize;
        _s.LockText = string.IsNullOrWhiteSpace(LockText.Text) ? L.T("تابع مع الأستاذ") : LockText.Text.Trim();
        _s.LockFontSize = LockFontSize.Value;
        bool lockChanged = oldText != _s.LockText || oldSize != _s.LockFontSize;
        _s.StreamQuality = (Quality.SelectedItem as StreamPreset)?.Key ?? "medium";
        _s.Fps = Fps.SelectedItem as int?;
        _s.BitrateKbps = CustomBitrate.IsChecked == true ? (int)BitrateKbps.Value : null;
        _s.Rdp8BitColor = Rdp8BitColor.IsChecked == true;
        _s.Multicast = Multicast.IsChecked == true;
        _s.ShareMethod = ShareRdp.IsChecked == true ? TeacherSettings.ShareRdp : TeacherSettings.ShareVideo;
        _s.SeparateCursor = SeparateCursor.IsChecked == true;
        _s.ShowClicks = ShowClicks.IsChecked == true;
        _s.ShowKeys = KeysNone.IsChecked != true;
        if (_s.ShowKeys) _s.KeysStyle = ChosenKeysStyle;
        _s.ShowTyping = ShowTyping.IsChecked == true;
        _s.KeysSize = (int)KeysSize.Value;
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
            || _s.AddonKeyboards != (AddonKeyboards.IsChecked == true)
            || _s.AddonResolution != (AddonResolution.IsChecked == true);
        _s.BlockCtrlAltDel = BlockCtrlAltDel.IsChecked == true;
        _s.DisableTaskManager = DisableTaskManager.IsChecked == true;
        _s.HideNetworkIcon = HideNetworkIcon.IsChecked == true;
        _s.KeepAwake = KeepAwake.IsChecked == true;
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
            // The new picture is kept even if a shipped one was picked after it.
            if (_newImagePath is not null) LockBackgrounds.UseFile(_newImagePath);
            if (_newBackground is not null && !(_newBackground == LockBackgrounds.Mine && _newImagePath is not null)) LockBackgrounds.Use(_newBackground);
            if (_newBackground is not null) _ctl.LoadLockImage();
            if (_newBackground is not null || lockChanged) _ctl.RefreshLocks();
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
}
