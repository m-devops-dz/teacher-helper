using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

public partial class MainWindow : Window
{
    readonly TeacherController _ctl;
    ShareBar? _shareBar;

    public MainWindow(TeacherController controller)
    {
        InitializeComponent();
        _ctl = controller;
        DataContext = _ctl;
        _ctl.Students.CollectionChanged += (_, _) => UpdateHints();
        _ctl.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TeacherController.IsSharing))
            {
                UpdateButtons();
                if (!_ctl.IsSharing) CloseKeyOverlay();
            }
            if (e.PropertyName is nameof(TeacherController.SortBy) or nameof(TeacherController.SortDescending)) UpdateSortArrows();
        };
        UpdateHints();
        UpdateButtons();
        ApplyAddons();
        StateChanged += (_, _) => { if (WindowState != WindowState.Minimized) _shownState = WindowState; };

        _gridTile = StudentList.ItemTemplate;
        _hoverTimer.Tick += (_, _) => ShowHover();
        _menuTimer.Tick += (_, _) => OpenTileMenu();
        // The popup is a window of its own: when it lands under the mouse (near the screen's edges, small tiles of
        // the room plan) the tile lost the mouse, the popup closed, the tile got it back... it flickered. The mouse
        // now goes through it.
        HoverPopup.Opened += (_, _) =>
        {
            if (HoverPopup.Child is { } child && PresentationSource.FromVisual(child) is HwndSource source)
                Native.AddExStyle(source.Handle, Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED | Native.WS_EX_NOACTIVATE);
        };
        _ctl.ClassesChanged += RefreshClassBox;
        _ctl.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(TeacherController.CurrentClass) or nameof(TeacherController.ClassChoice)) RefreshClassBox();
        };
        _ctl.Students.CollectionChanged += (_, _) => RoomPanel?.InvalidateVisual();
        _ctl.MultiseatRestartSuggested += pcs => Dispatcher.BeginInvoke(new Action(async () =>
        {
            var names = string.Join(L.T("، "), pcs.Select(p => p.PcName));
            if (Dialogs.Confirm(L.T("انتهى تحديث برنامج التلميذ على حواسيب متعددة المقاعد: {0}.\n\n", names) +
                                L.T("البرنامج يعمل الآن في مقعد واحد فقط من كل حاسوب، ويعود إلى المقاعد الأخرى بعد إعادة تشغيل الحاسوب أو عندما يسجّل تلاميذها الخروج ثم الدخول من جديد (إيقاف المقاعد وتشغيلها في MultiSeat لا يكفي).\n\n") +
                                (_ctl.Quiz is null ? "" : L.T("تنبيه: اختبار جارٍ الآن. يتوقف عند إعادة التشغيل ثم يعود إلى كل مقعد بالإجابات التي وصلتك.\n\n")) +
                                L.T("هل تريد إعادة تشغيل هذه الحواسيب الآن؟ (سيُغلق كل ما هو مفتوح عليها في كل المقاعد)")))
                await _ctl.PowerAsync(pcs, PowerAction.Restart);
        }));
        _ctl.SeatQuestionAsked += q => { _seatQuestions.Enqueue(q); Dispatcher.BeginInvoke(new Action(AskSeats)); };
        _ctl.StudentFilesReceived += OnStudentFilesReceived;
        RefreshClassBox();
        ApplyView();
        ContentRendered += (_, _) =>
        {
            if (_ctl.Quiz is { } resumed) ShowQuizResults(resumed);
            // A few seconds after the dashboard is up, not on top of the program's own start.
            var tip = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            tip.Tick += (_, _) =>
            {
                tip.Stop();
                if (WiredTip.Due(_ctl.Settings)) Dialogs.Info(WiredTip.Text);
            };
            tip.Start();
        };

        // Files dropped on the window: send them to the selected PCs (or the class).
        AllowDrop = true;
        Drop += async (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
            await SendFilesAsync(files);
        };
    }

    /// <summary>Like NetSupport: actions apply to the selected PCs, or to the whole class when nothing is selected.</summary>
    /// <summary>"" = all, "thawed" / "frozen" = show only online PCs in that Deep Freeze state.</summary>
    string _freezeFilter = "";

    void FreezeFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _freezeFilter = (FreezeFilterBox.SelectedValue as string) ?? "";
        ApplyFreezeFilter();
    }

    /// <summary>Re-applies the Deep Freeze filter (also call after status updates so it stays current).</summary>
    public void ApplyFreezeFilter()
    {
        if (StudentList?.ItemsSource is null) return;
        var view = CollectionViewSource.GetDefaultView(StudentList.ItemsSource);
        if (view is null) return;
        view.Filter = _freezeFilter.Length == 0
            ? null
            : o => o is StudentItem s && s.Online && s.DeepFreeze == _freezeFilter;
        view.Refresh();
    }

    IReadOnlyList<StudentItem> Targets()
    {
        var selected = StudentList.SelectedItems.Cast<StudentItem>().ToList();
        return selected.Count > 0 ? selected : _ctl.Students.ToList();
    }

    string TargetDescription()
    {
        int n = StudentList.SelectedItems.Count;
        return n > 0 ? L.T("{0} حاسوب محدد", n) : L.T("جميع الحواسيب");
    }

    void UpdateHints()
    {
        EmptyHint.Visibility = _ctl.Students.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateSelectionText();
    }

    void UpdateSelectionText() =>
        SelectionText.Text = L.T("الأوامر ستُطبَّق على: {0}", TargetDescription());

    void UpdateButtons()
    {
        // The teacher's share was replaced by a student's (from the viewer window): its bar goes, the dashboard comes back.
        if (_shareBar is not null && _ctl.Exhibited is not null)
        {
            _shareBar.Close();
            _shareBar = null;
            RestoreWindow();
        }
        ShareButton.IsEnabled = !_ctl.IsSharing;
        StopShareButton.IsEnabled = _ctl.IsSharing;
    }

    // ---------------------------------------------------------------- actions

    async void Lock_Click(object sender, RoutedEventArgs e) => await _ctl.LockAsync(Targets());

    // ---- right-click on "lock": another text for this lock, and the background picture

    void LockMenu_Opened(object sender, RoutedEventArgs e)
    {
        var menu = (ContextMenu)sender;
        var s = _ctl.Settings;
        menu.Items.Clear();
        menu.Items.Add(new MenuItem { Header = L.T("قفل {0} مع الرسالة:", TargetDescription()), IsEnabled = false });
        foreach (var text in TeacherSettings.LockSuggestions.Concat(s.RecentLockTexts).Concat(new[] { s.LockText }).Distinct())
        {
            var item = new MenuItem { Header = new TextBlock { Text = OneLine(text), FlowDirection = L.FlowOf(text) } };
            if (text == s.LockText)
            {
                item.FontWeight = FontWeights.Bold;
                item.ToolTip = L.T("الرسالة المعتادة لزر «قفل» (تتغير من إعدادات شاشة القفل)");
            }
            item.Click += async (_, _) => await _ctl.LockAsync(Targets(), text);
            menu.Items.Add(item);
        }
        var other = new MenuItem { Header = L.T("رسالة أخرى...") };
        other.Click += async (_, _) =>
        {
            var targets = Targets(); // the selection before the dialog
            var text = Dialogs.Ask(this, L.T("قفل"), L.T("الرسالة التي تظهر على شاشات التلاميذ:"), s.RecentLockTexts.FirstOrDefault())?.Trim();
            if (string.IsNullOrEmpty(text)) return;
            if (!TeacherSettings.LockSuggestions.Contains(text))
            {
                s.RecentLockTexts = new[] { text! }.Concat(s.RecentLockTexts.Where(t => t != text)).Take(TeacherSettings.MaxRecentLockTexts).ToList();
                s.Save();
            }
            await _ctl.LockAsync(targets, text);
        };
        menu.Items.Add(other);
        menu.Items.Add(new Separator());

        var pictures = new MenuItem { Header = L.T("صورة الخلفية") };
        var current = LockBackgrounds.Current();
        foreach (var id in LockBackgrounds.Choices())
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Border
            {
                Width = 96, Height = 54, Margin = new Thickness(0, 2, 10, 2), Background = new SolidColorBrush(Color.FromRgb(0x15, 0x56, 0x92)),
                Child = new Image { Source = LockBackgrounds.Picture(id, 192), Stretch = Stretch.UniformToFill }, ClipToBounds = true,
            });
            row.Children.Add(new TextBlock { Text = LockBackgrounds.Name(id), VerticalAlignment = VerticalAlignment.Center });
            var item = new MenuItem { Header = row, IsChecked = id == current };
            item.Click += (_, _) => SetLockPicture(() => LockBackgrounds.Use(id));
            pictures.Items.Add(item);
        }
        pictures.Items.Add(new Separator());
        var file = new MenuItem { Header = L.T("صورة من حاسوبي...") };
        file.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = L.T("صور|*.jpg;*.jpeg;*.png;*.bmp") };
            if (dlg.ShowDialog(this) == true) SetLockPicture(() => LockBackgrounds.UseFile(dlg.FileName));
        };
        pictures.Items.Add(file);
        menu.Items.Add(pictures);

        var settings = new MenuItem { Header = L.T("إعدادات شاشة القفل...") };
        settings.Click += (_, _) => OpenSettings("PageLock");
        menu.Items.Add(settings);
    }

    static string OneLine(string text)
    {
        text = string.Join(" ", text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
        return text.Length <= 60 ? text : text.Substring(0, 60) + "...";
    }

    void SetLockPicture(Action set)
    {
        try
        {
            set();
            _ctl.LoadLockImage();
            _ctl.RefreshLocks();
            _ctl.Activity = L.T("صورة شاشة القفل: {0}", LockBackgrounds.Name(LockBackgrounds.Current()));
        }
        catch (Exception ex)
        {
            Log.Error("Changing the lock picture failed", ex);
            Dialogs.Warn(L.T("تعذر حفظ صورة الخلفية: ") + ex.Message);
        }
    }

    async void Unlock_Click(object sender, RoutedEventArgs e) => await _ctl.UnlockAsync(Targets());

    async void Share_Click(object sender, RoutedEventArgs e)
    {
        if (_ctl.IsSharing) return;
        var targets = Targets();
        if (!targets.Any(t => t.Online))
        {
            Dialogs.Warn(L.T("لا يوجد أي حاسوب متصل."));
            return;
        }
        var error = await _ctl.StartShareAsync(targets);
        if (error is not null)
        {
            Dialogs.Warn(error);
            return;
        }

        _stateBeforeShare = WindowState;
        WindowState = WindowState.Minimized;
        _shareBar = new ShareBar(targets.Count(t => t.Online));
        _shareBar.StopRequested += async () => await StopShareAsync();
        _shareBar.OpenRequested += RestoreWindow;
        var bar = _shareBar;
        bar.ShowCursor(_ctl.Settings.SeparateCursor,
            _ctl.Settings.SeparateCursor && !_ctl.SeparateCursorActive ? TeacherController.OldStudentsCursorNote : null);
        bar.CursorToggled += async on =>
        {
            // The capture restarts (about a second). Only this button waits: the whole bar used to, and a PC on a
            // dead Wi-Fi link could keep "stop" unclickable for minutes (or for good when the restart failed).
            bar.CursorButton.IsEnabled = false;
            string? note = null;
            try { note = await _ctl.SetSeparateCursorAsync(on); }
            catch (Exception ex) { Log.Error("Pointer mode not changed", ex); }
            finally { bar.CursorButton.IsEnabled = true; }
            bar.ShowCursor(on, note);
        };
        bar.AllowCloseToggled += async allow =>
        {
            bar.ShowAllowClose(allow);
            try { await _ctl.SetShareAllowCloseAsync(allow); }
            catch (Exception ex) { Log.Error("Close permission not sent", ex); }
        };
        bar.ShowKeys(_ctl.Settings.ShowKeys);
        bar.KeysToggled += on =>
        {
            _ctl.Settings.ShowKeys = on;
            _ctl.Settings.Save();
            bar.ShowKeys(on);
            if (!on) _keyOverlay?.HideKeys();
        };
        bar.Show();
        CloseKeyOverlay();
        _keyOverlay = new KeyOverlay(_ctl.Settings);
        _keyOverlay.Begin();
    }

    KeyOverlay? _keyOverlay;

    void CloseKeyOverlay()
    {
        _keyOverlay?.Close();
        _keyOverlay = null;
    }

    /// <summary>Back to the size the window had before sharing (normally maximized).</summary>
    void RestoreWindow()
    {
        WindowState = _stateBeforeShare;
        Activate();
    }

    WindowState _stateBeforeShare = WindowState.Maximized;

    async void StopShare_Click(object sender, RoutedEventArgs e) => await StopShareAsync();

    async void ClearReplay_Click(object sender, RoutedEventArgs e) => await _ctl.ClearReplayAsync(Targets());

    async void ClearReplayAll_Click(object sender, RoutedEventArgs e) => await _ctl.ClearReplayAsync(_ctl.Students.ToList());

    /// <summary>Tray menu: share my screen with the class, or stop when already sharing.</summary>
    public async void ToggleShareFromTray()
    {
        if (_ctl.IsSharing) await StopShareAsync();
        else Share_Click(this, new RoutedEventArgs());
    }

    public bool IsSharing => _ctl.IsSharing;

    async Task StopShareAsync()
    {
        _shareBar?.Close();
        _shareBar = null;
        await _ctl.StopShareAsync();
        RestoreWindow();
    }

    async void Clean_Click(object sender, RoutedEventArgs e)
    {
        var text = L.T("سيتم إغلاق كل البرامج المفتوحة (Word، المتصفحات، نوافذ المستكشف...) على {0} دون حفظ.\n\nهل تريد المتابعة؟", TargetDescription());
        if (!Dialogs.Confirm(text)) return;
        await _ctl.CleanAsync(Targets());
    }

    async void Run_Click(object sender, RoutedEventArgs e)
    {
        var targets = Targets();
        var run = RunDialog.Ask(this, _ctl.Settings, TargetDescription());
        if (run is not null) await _ctl.RunAsync(targets, run.Run, run.AdminUser, run.AdminPassword);
    }

    async void SendFiles_Click(object sender, RoutedEventArgs e) => await SendFilesAsync(null);

    async void ResendFiles_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!await _ctl.ResendFailedFilesAsync()) Dialogs.Warn(L.T("لا توجد حواسيب فشل وصول الملفات إليها."));
        }
        catch (Exception ex)
        {
            Dialogs.Warn(L.T("تعذر إرسال الملفات: ") + ex.Message);
        }
    }

    string? _lastReceivedDir;

    void OnStudentFilesReceived(StudentItem item, string dir, List<string> saved)
    {
        _lastReceivedDir = dir;
        var names = string.Join(L.T("، "), saved.Take(3).Select(System.IO.Path.GetFileName));
        if (saved.Count > 3) names += $" (+{saved.Count - 3})";
        FilesBannerText.Text = L.T("استُلم {0} ملف من {1}: {2}", saved.Count, item.DisplayName, names);
        FilesBanner.Visibility = Visibility.Visible;
        try { System.Media.SystemSounds.Asterisk.Play(); } catch { }
    }

    void OpenBannerFolder_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_lastReceivedDir) && System.IO.Directory.Exists(_lastReceivedDir))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{_lastReceivedDir}\"") { UseShellExecute = true });
        else
            _ctl.OpenStudentFilesFolder();
    }

    void CloseFilesBanner_Click(object sender, RoutedEventArgs e) =>
        FilesBanner.Visibility = Visibility.Collapsed;

    void StudentFiles_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { FlowDirection = L.Flow, PlacementTarget = (UIElement)sender };
        var toggle = new MenuItem
        {
            Header = L.T("السماح للتلاميذ بإرسال الملفات"),
            IsCheckable = true,
            IsChecked = _ctl.AllowStudentFiles,
        };
        toggle.Click += (_, _) => _ctl.AllowStudentFiles = toggle.IsChecked;
        menu.Items.Add(toggle);
        menu.Items.Add(new Separator());
        var open = new MenuItem { Header = L.T("فتح مجلد ملفات التلاميذ") };
        open.Click += (_, _) => _ctl.OpenStudentFilesFolder();
        menu.Items.Add(open);
        var clear = new MenuItem { Header = L.T("مسح علامات الإرسال (حصة جديدة)"), IsEnabled = _ctl.AnyStudentSentFiles };
        clear.Click += (_, _) =>
        {
            _ctl.ClearAllSentFiles();
            FilesBanner.Visibility = Visibility.Collapsed;
        };
        menu.Items.Add(clear);
        menu.IsOpen = true;
    }

    void OpenStudentFiles_Click(object sender, RoutedEventArgs e) =>
        _ctl.OpenStudentFilesFolder(StudentList.SelectedItem as StudentItem);

    async Task SendFilesAsync(IEnumerable<string>? files)
    {
        var targets = Targets();
        var request = SendFilesDialog.Ask(this, _ctl.Settings, TargetDescription(), files);
        if (request is null) return;
        // The table shows each PC's result on one line (received, already there, failed and why).
        if (!_ctl.DetailsView)
        {
            _ctl.DetailsView = true;
            ApplyView();
        }
        try
        {
            await _ctl.SendFilesAsync(targets, request.Paths, request.Destination, request.Overwrite, request.CloseUsers);
        }
        catch (Exception ex)
        {
            Dialogs.Warn(L.T("تعذر إرسال الملفات: ") + ex.Message);
        }
    }

    void Power_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { FlowDirection = L.Flow, PlacementTarget = (UIElement)sender };
        if (_ctl.Settings.AddonWake)
        {
            var wake = new MenuItem { Header = L.T("تشغيل الحواسيب المطفأة (Wake-on-LAN)") };
            wake.Click += async (_, _) => await _ctl.WakeAsync(Targets());
            menu.Items.Add(wake);
            menu.Items.Add(new Separator());
        }
        menu.Items.Add(PowerItem(L.T("إيقاف التشغيل"), PowerAction.Shutdown));
        menu.Items.Add(PowerItem(L.T("إعادة التشغيل"), PowerAction.Restart));
        menu.Items.Add(PowerItem(L.T("تسجيل الخروج"), PowerAction.Logoff));
        if (_ctl.Settings.AddonDeepFreeze)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(DeepFreezeItem(L.T("إعادة التشغيل بدون تجميد (Deep Freeze)"), frozen: false));
            menu.Items.Add(DeepFreezeItem(L.T("إعادة التشغيل مع التجميد (Deep Freeze)"), frozen: true));
        }
        if (_ctl.Settings.AddonFreez)
        {
            menu.Items.Add(new Separator());
            var freez = new MenuItem { Header = L.T("تجميد قاعتي") };
            freez.Items.Add(FreezItem(L.T("إعادة التشغيل مع التجميد"), FreezAction.Freeze));
            freez.Items.Add(FreezItem(L.T("إعادة التشغيل بدون تجميد"), FreezAction.Thaw));
            freez.Items.Add(FreezItem(L.T("إعادة تشغيل واحدة بدون تجميد (لتثبيت برنامج أو تحديثات)"), FreezAction.ThawOnce));
            freez.Items.Add(new Separator());
            var install = new MenuItem { Header = L.T("تثبيت تجميد قاعتي على الحواسيب...") };
            install.Click += async (_, _) => await FreezInstallAsync();
            freez.Items.Add(install);
            var password = new MenuItem { Header = L.T("كلمة سر لوحة التجميد...") };
            password.Click += async (_, _) => await FreezPasswordAsync();
            freez.Items.Add(password);
            var uninstall = new MenuItem { Header = L.T("إزالة تجميد قاعتي...") };
            uninstall.Click += async (_, _) => await FreezUninstallAsync();
            freez.Items.Add(uninstall);
            menu.Items.Add(freez);
        }
        menu.IsOpen = true;
    }

    // ---- "تجميد قاعتي" (Freez)

    MenuItem FreezItem(string header, string action)
    {
        var item = new MenuItem { Header = header };
        item.Click += async (_, _) =>
        {
            var targets = Targets();
            int online = targets.Count(t => t.Online);
            if (online == 0) { Dialogs.Warn(L.T("لا يوجد حاسوب متصل.")); return; }
            if (!Dialogs.Confirm(L.T("{0} (تجميد قاعتي): {1} ({2} متصل).\nالعمل غير المحفوظ عند التلاميذ سيضيع.\n\nهل تريد المتابعة؟", header, TargetDescription(), online)))
                return;
            await _ctl.FreezAsync(targets, action, boots: action == FreezAction.ThawOnce ? 1 : 0, restart: true);
        };
        return item;
    }

    async Task FreezInstallAsync()
    {
        var targets = Targets();
        int online = targets.Count(t => t.Online);
        if (online == 0) { Dialogs.Warn(L.T("لا يوجد حاسوب متصل.")); return; }
        var setup = TeacherController.FreezSetupPath;
        if (!File.Exists(setup))
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = L.T("اختر FreezSetup.exe"), Filter = "FreezSetup.exe|FreezSetup*.exe" };
            if (dlg.ShowDialog(this) != true) return;
            setup = dlg.FileName;
        }
        if (!Dialogs.Confirm(L.T("تثبيت تجميد قاعتي على {0} ({1} متصل)؟\n\n", TargetDescription(), online) +
                             L.T("يُعاد تشغيل كل حاسوب تلقائياً (مرتين في Windows 64 بت)، ثم يصبح القرص C: مجمّداً. الأقراص الأخرى (D: ...) لا تُجمَّد.\nفي Windows 64 بت يجب تعطيل Secure Boot في BIOS الحاسوب مسبقاً.\nالحواسيب التي عليها Deep Freeze لا يُثبَّت عليها.\n\nهل تريد المتابعة؟")))
            return;
        await _ctl.FreezInstallAsync(targets, setup);
    }

    async Task FreezPasswordAsync()
    {
        var targets = Targets();
        if (!targets.Any(t => t.Online)) { Dialogs.Warn(L.T("لا يوجد حاسوب متصل.")); return; }
        var password = Dialogs.AskPassword(this, L.T("تجميد قاعتي"),
            L.T("كلمة سر لوحة التجميد على الحواسيب (اتركها فارغة لحذفها). تُحفظ على الحواسيب غير المجمّدة فقط:"));
        if (password is null) return;
        await _ctl.FreezAsync(targets, FreezAction.Password, password: password);
    }

    async Task FreezUninstallAsync()
    {
        var targets = Targets();
        int online = targets.Count(t => t.Online);
        if (online == 0) { Dialogs.Warn(L.T("لا يوجد حاسوب متصل.")); return; }
        if (!Dialogs.Confirm(L.T("إزالة تجميد قاعتي من {0} ({1} متصل)؟\n\n", TargetDescription(), online) +
                             L.T("الحواسيب المجمّدة يُعاد تشغيلها أولاً بدون تجميد، ثم يُزال البرنامج وتُعاد مرة أخرى (اترك برنامج قاعتي مفتوحاً حتى تنتهي).\n\nهل تريد المتابعة؟")))
            return;
        await _ctl.FreezAsync(targets, FreezAction.Uninstall);
    }

    MenuItem PowerItem(string header, string action)
    {
        var item = new MenuItem { Header = header };
        item.Click += async (_, _) => await PowerAsync(header, action);
        return item;
    }

    /// <summary>The Deep Freeze password, kept only in memory for this session (the teacher types it once).</summary>
    string? _dfPassword;

    MenuItem DeepFreezeItem(string header, bool frozen)
    {
        var item = new MenuItem { Header = header };
        item.Click += async (_, _) => await DeepFreezeAsync(header, frozen);
        return item;
    }

    async Task DeepFreezeAsync(string verb, bool frozen)
    {
        var targets = Targets();
        int online = targets.Count(t => t.Online);
        if (online == 0) { Dialogs.Warn(L.T("لا يوجد حاسوب متصل.")); return; }
        if (string.IsNullOrEmpty(_dfPassword))
        {
            _dfPassword = Dialogs.AskPassword(this, "Deep Freeze", L.T("كلمة سر Deep Freeze (تُحفظ في الذاكرة لهذه الجلسة فقط):"));
            if (string.IsNullOrEmpty(_dfPassword)) return;
        }
        if (!Dialogs.Confirm(L.T("{0}: {1} ({2} متصل).\nالعمل غير المحفوظ عند التلاميذ سيضيع.\n\nهل تريد المتابعة؟", verb, TargetDescription(), online)))
            return;
        await _ctl.DeepFreezeAsync(targets, frozen, _dfPassword!);
    }

    async void Shutdown_Click(object sender, RoutedEventArgs e) => await PowerAsync(L.T("إيقاف التشغيل"), PowerAction.Shutdown);

    async void Restart_Click(object sender, RoutedEventArgs e) => await PowerAsync(L.T("إعادة التشغيل"), PowerAction.Restart);

    async Task PowerAsync(string verb, string action)
    {
        var targets = Targets();
        if (!Dialogs.Confirm(L.T("{0}: {1} ({2} متصل).\nالعمل غير المحفوظ عند التلاميذ سيضيع.\n\nهل تريد المتابعة؟", verb, TargetDescription(), targets.Count(t => t.Online))))
            return;
        await _ctl.PowerAsync(targets, action);
    }

    /// <summary>Class-wide, applied at once to every PC online (and to the others when they connect).</summary>
    void Protect_Click(object sender, RoutedEventArgs e)
    {
        var s = _ctl.Settings;
        var menu = new ContextMenu { FlowDirection = L.Flow, PlacementTarget = (UIElement)sender };
        menu.Items.Add(ProtectItem(L.T("تعطيل مدير المهام (Task Manager)"), s.DisableTaskManager, on => s.DisableTaskManager = on));
        menu.Items.Add(ProtectItem(L.T("تعطيل خيارات Ctrl+Alt+Del (تغيير كلمة السر، تسجيل الخروج)"), s.BlockCtrlAltDel, on => s.BlockCtrlAltDel = on));
        menu.Items.Add(ProtectItem(L.T("إخفاء رمز الشبكة من شريط المهام (Windows 7–10)"), s.HideNetworkIcon, on => s.HideNetworkIcon = on));
        menu.Items.Add(ProtectItem(L.T("منع السكون وشاشة التوقف وتوفير طاقة بطاقة الشبكة"), s.KeepAwake, on => s.KeepAwake = on));
        menu.Items.Add(new Separator());
        var wifi = new MenuItem { Header = s.AllowedSsids.Count == 0 ? L.T("شبكات الواي فاي المسموحة...") : L.T("شبكات الواي فاي المسموحة ({0})...", s.AllowedSsids.Count) };
        wifi.Click += (_, _) => WifiDialog.Open(this, _ctl);
        menu.Items.Add(wifi);
        var airplane = ProtectItem(L.T("منع وضع الطائرة (مع الشبكات المسموحة، Windows 8–11)"), s.BlockAirplaneMode, on => s.BlockAirplaneMode = on);
        airplane.IsEnabled = s.AllowedSsids.Count > 0;
        if (!airplane.IsEnabled) airplane.ToolTip = L.T("حدّد أولاً شبكات الواي فاي المسموحة");
        ToolTipService.SetShowOnDisabled(airplane, true);
        menu.Items.Add(airplane);
        if (s.AddonKeyboards)
        {
            menu.Items.Add(new Separator());
            var keyboards = new MenuItem { Header = KeyboardsDialog.ButtonText(s) };
            keyboards.Click += (_, _) => KeyboardsDialog.Open(this, _ctl);
            menu.Items.Add(keyboards);
        }
        menu.IsOpen = true;
    }

    MenuItem ProtectItem(string header, bool isOn, Action<bool> set)
    {
        var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = isOn };
        item.Click += (_, _) =>
        {
            set(item.IsChecked);
            _ctl.Settings.Save();
            _ctl.ApplyRestrictions();
            _ctl.Activity = (item.IsChecked ? L.T("تم تفعيل: ") : L.T("تم إلغاء: ")) + header;
        };
        return item;
    }

    void Todo_Click(object sender, RoutedEventArgs e) => TodoListWindow.Open(this, _ctl, Targets, TargetDescription);

    void Results_Click(object sender, RoutedEventArgs e) => ResultsWindow.Open(this, _ctl, Targets, TargetDescription);

    QuizResultsWindow? _quizWindow;

    async void Quiz_Click(object sender, RoutedEventArgs e)
    {
        // A quiz is running: show its results instead of starting another one.
        if (_ctl.Quiz is { } running)
        {
            ShowQuizResults(running);
            return;
        }
        var targets = Targets();
        var editor = new QuizEditorWindow(this, TargetDescription(), _ctl.Settings, targets);
        if (editor.ShowDialog() != true || editor.Result is null || editor.Setup is null) return;
        await _ctl.StartQuizAsync(editor.Result, editor.Setup, targets);
        if (_ctl.Quiz is { } session) ShowQuizResults(session);
    }

    void ShowQuizResults(QuizSession session)
    {
        if (_quizWindow is null || !_quizWindow.IsLoaded)
        {
            _quizWindow = new QuizResultsWindow(_ctl, session) { Owner = this };
            _quizWindow.Show();
        }
        _quizWindow.Activate();
    }

    // ---------------------------------------------------------------- watching one student

    async void Tile_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || (sender as ListBoxItem)?.DataContext is not StudentItem item) return;
        e.Handled = true;
        await WatchAsync(item);
    }

    async void Watch_Click(object sender, RoutedEventArgs e)
    {
        if (StudentList.SelectedItem is StudentItem item) await WatchAsync(item);
    }

    async void Control_Click(object sender, RoutedEventArgs e)
    {
        if (StudentList.SelectedItem is StudentItem item) await WatchAsync(item, control: true);
    }

    async void Exhibit_Click(object sender, RoutedEventArgs e)
    {
        if (StudentList.SelectedItem is not StudentItem item) return;
        if (_ctl.IsSharing && _ctl.Exhibited is null)
        {
            if (!Dialogs.Confirm(L.T("شاشتك معروضة الآن على التلاميذ. هل تريد إيقافها وعرض شاشة هذا التلميذ بدلاً منها؟"))) return;
            await StopShareAsync();
        }
        var error = await _ctl.ExhibitAsync(item);
        if (error is not null) Dialogs.Warn(error);
    }

    async Task WatchAsync(StudentItem item, bool control = false)
    {
        var error = await _ctl.WatchAsync(item, control);
        if (error is not null) Dialogs.Warn(error);
    }

    // ---------------------------------------------------------------- double right-click = take control

    // The tile's menu waits for the double-click time: a second right-click before then takes control instead.
    readonly DispatcherTimer _menuTimer = new();
    ListBoxItem? _menuTile;
    DateTime _rightDown;

    async void Tile_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBoxItem tile) return;
        if (e.ClickCount >= 2 && tile == _menuTile && _menuTimer.IsEnabled && tile.DataContext is StudentItem item)
        {
            e.Handled = true;
            _menuTimer.Stop();
            _menuTile = null;
            HideHover();
            await WatchAsync(item, control: true);
            return;
        }
        _rightDown = DateTime.UtcNow;
    }

    void Tile_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not ListBoxItem tile || e.CursorLeft < 0) return; // keyboard (menu key): open at once
        e.Handled = true;
        _menuTile = tile;
        var wait = TimeSpan.FromMilliseconds(GetDoubleClickTime()) - (DateTime.UtcNow - _rightDown);
        _menuTimer.Stop();
        _menuTimer.Interval = wait > TimeSpan.FromMilliseconds(1) ? wait : TimeSpan.FromMilliseconds(1);
        _menuTimer.Start();
    }

    void OpenTileMenu()
    {
        _menuTimer.Stop();
        var tile = _menuTile;
        _menuTile = null;
        if (tile is null || !tile.IsLoaded || tile.ContextMenu is not { } menu) return;
        HideHover();
        menu.PlacementTarget = tile;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    [DllImport("user32.dll")]
    static extern uint GetDoubleClickTime();

    void Helped_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in StudentList.SelectedItems.Cast<StudentItem>().ToList()) _ctl.LowerHand(item);
    }

    void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (StudentList.SelectedItem is not StudentItem item) return;
        var name = Dialogs.Ask(this, L.T("إعادة تسمية"), L.T("اسم يظهر بدل «{0}» (مثلاً: طاولة 3):", item.PcName), item.Alias);
        if (name is not null) _ctl.Rename(item, name);
    }

    void Forget_Click(object sender, RoutedEventArgs e) => ForgetSelected();

    /// <summary>Removes the selected PCs that are not connected (a connected PC would come straight back).</summary>
    void ForgetSelected()
    {
        var offline = StudentList.SelectedItems.Cast<StudentItem>().Where(i => !i.Online).ToList();
        if (offline.Count == 0)
        {
            Dialogs.Info(L.T("حدد حاسوباً غير متصل لحذفه من القائمة."));
            return;
        }
        if (!Dialogs.Confirm(L.T("حذف {0} حاسوب غير متصل من القائمة؟\n(يعود تلقائياً إذا اتصل مرة أخرى)", offline.Count))) return;
        foreach (var item in offline) _ctl.Forget(item);
    }

    void StudentList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete) ForgetSelected();
    }

    void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    // ---------------------------------------------------------------- groups

    void Classes_Click(object sender, RoutedEventArgs e) => ClassesWindow.Open(this, _ctl, Targets(), TargetDescription());

    /// <summary>The group in the lab now; without one, the teacher picks (or creates) it first.</summary>
    void Attendance_Click(object sender, RoutedEventArgs e)
    {
        var cls = _ctl.CurrentClass;
        if (cls is null)
        {
            if (_ctl.Settings.Classes.Count == 0)
            {
                Dialogs.Info(L.T("لا يوجد أي فوج بعد.\n\nأنشئ الفوج (مثلاً 1ع5 فوج2) وسجّل تلاميذه: زر الأفواج في الشريط الجانبي ← فوج جديد ← تسجيل التلاميذ من حواسيبهم."));
                ClassesWindow.Open(this, _ctl, Targets(), TargetDescription());
                return;
            }
            Dialogs.Info(L.T("لا يوجد فوج في هذا التوقيت: اختر الفوج من القائمة «الفوج» فوق الحواسيب ثم اضغط «الحضور»."));
            ClassBox.IsDropDownOpen = true;
            return;
        }
        AttendanceWindow.Open(this, _ctl, cls);
    }

    void Seat_Click(object sender, RoutedEventArgs e)
    {
        if (StudentList.SelectedItem is StudentItem item) SeatDialog.Open(this, _ctl, item);
    }

    bool _fillingClassBox;

    /// <summary>"By the timetable (now: 1ع5 فوج2)", each group, "no group".</summary>
    readonly Queue<SeatQuestion> _seatQuestions = new();
    bool _askingSeat;

    /// <summary>
    /// Multiseat PC: a user not seen on any seat signed in while a seat of that PC is free. One question at a time;
    /// the guess stays when the window is closed, and a seat whose user signed out meanwhile is not asked about.
    /// </summary>
    void AskSeats()
    {
        if (_askingSeat) return;
        _askingSeat = true;
        try
        {
            while (_seatQuestions.Count > 0)
            {
                var q = _seatQuestions.Dequeue();
                if (q.Session.Closed || q.Provisional.Session != q.Session) continue;
                var seats = q.Candidates.Where(c => c == q.Provisional || (!c.Online && _ctl.Students.Contains(c))).ToList();
                var options = seats.Select(s => SeatLabel(s, s == q.Provisional ? q.PreviousUser : s.User))
                                   .Concat(new[] { L.T("شاشة أخرى (مقعد جديد)") }).ToList();
                var owner = IsVisible && WindowState != WindowState.Minimized ? this : null;
                int i = Dialogs.Choose(owner, L.T("حاسوب متعدد المقاعد"),
                    L.T("سجّل المستخدم \"{0}\" الدخول على الحاسوب {1}.\nعلى أي شاشة يجلس؟", q.User, q.Provisional.PcName), options);
                if (i < 0) continue;
                _ctl.AnswerSeat(q, i < seats.Count ? seats[i] : null);
            }
        }
        finally
        {
            _askingSeat = false;
        }

        // "أحمد / محمد — PC · seat1   (آخر مستخدم: seat1)": the group students there, the seat, who signed out of it.
        static string SeatLabel(StudentItem seat, string? lastUser) =>
            (seat.StudentNames is null ? seat.PcLabel : seat.StudentNames + "  —  " + seat.PcLabel) +
            (string.IsNullOrWhiteSpace(lastUser) ? "" : L.T("   (آخر مستخدم: ") + lastUser!.Trim() + ")");
    }

    void RefreshClassBox()
    {
        _fillingClassBox = true;
        ClassBox.Items.Clear();
        var auto = _ctl.ClassChoice is null && _ctl.CurrentClass is { } now ? L.T("حسب التوقيت: ") + now.Name : L.T("حسب التوقيت");
        ClassBox.Items.Add(new ComboBoxItem { Content = auto, Tag = null });
        foreach (var c in _ctl.Settings.Classes) ClassBox.Items.Add(new ComboBoxItem { Content = c.Name, Tag = c.Id, ToolTip = c.Label });
        ClassBox.Items.Add(new ComboBoxItem { Content = L.T("بدون فوج (أسماء الحواسيب)"), Tag = "" });
        var choice = _ctl.ClassChoice;
        ClassBox.SelectedItem = ClassBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == choice) ?? ClassBox.Items[0];
        _fillingClassBox = false;
    }

    void ClassBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingClassBox || ClassBox.SelectedItem is not ComboBoxItem item) return;
        var choice = (string?)item.Tag;
        // After the selection change: the list is rebuilt when the group changes.
        Dispatcher.BeginInvoke(new Action(() => _ctl.ClassChoice = choice));
    }

    // ---------------------------------------------------------------- room plan

    readonly DataTemplate _gridTile;

    RoomPanel? RoomPanel => FindChild<RoomPanel>(StudentList);

    static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t) return t;
            if (FindChild<T>(child) is { } found) return found;
        }
        return null;
    }

    bool _applyingView;

    /// <summary>Pictures in rows, the details list (a table, no pictures) or the room plan.</summary>
    void ApplyView()
    {
        bool room = _ctl.RoomView, details = !room && _ctl.DetailsView;
        HideHover();
        StudentList.View = details ? (ViewBase)FindResource("DetailsGrid") : null;
        StudentList.ItemContainerStyle = (Style)FindResource(details ? "RowItem" : "TileItem");
        StudentList.ItemsPanel = (ItemsPanelTemplate)FindResource(room ? "RoomPanel" : details ? "ListPanel" : "GridPanel");
        StudentList.ItemTemplate = room ? (DataTemplate)FindResource("RoomTile") : details ? null : _gridTile;
        // The plan fits the visible area; the rows of tiles scroll; the table's columns may be wider than the window.
        ScrollViewer.SetVerticalScrollBarVisibility(StudentList, room ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(StudentList, details ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled);
        ZoomPanel.Visibility = room || details ? Visibility.Collapsed : Visibility.Visible;
        SortPanel.Visibility = room ? Visibility.Collapsed : Visibility.Visible;
        EditRoomButton.Visibility = room ? Visibility.Visible : Visibility.Collapsed;
        StudentList.Padding = room ? new Thickness(8, 0, 8, 20) : details ? new Thickness(16, 0, 16, 0) : new Thickness(8, 0, 8, 0);
        _applyingView = true;
        ViewBox.SelectedValue = room ? "room" : details ? "details" : "tiles";
        _applyingView = false;
        if (!room) _ctl.RoomEditing = false;
        EditRoomButton.Content = _ctl.RoomEditing ? L.T("✓ إنهاء التحريك") : L.T("تحريك الحواسيب");
        EditRoomButton.FontWeight = _ctl.RoomEditing ? FontWeights.Bold : FontWeights.Normal;
        UpdateSortArrows();
    }

    void ViewBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_applyingView || !IsLoaded) return;
        switch (ViewBox.SelectedValue as string)
        {
            case "room":
                _ctl.RoomView = true;
                break;
            case "details":
                _ctl.DetailsView = true;
                break;
            default:
                _ctl.RoomView = false;
                _ctl.DetailsView = false;
                break;
        }
        ApplyView(); // also puts the choice back when the room shape was cancelled
    }

    readonly Dictionary<GridViewColumnHeader, string> _headerText = new();

    void DetailsHeader_Click(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is GridViewColumnHeader { Tag: string key }) _ctl.SortByColumn(key);
    }

    /// <summary>▲ / ▼ on the details list's header of the sort column.</summary>
    void UpdateSortArrows()
    {
        foreach (var column in ((GridView)FindResource("DetailsGrid")).Columns)
        {
            if (column.Header is not GridViewColumnHeader header) continue;
            if (!_headerText.TryGetValue(header, out var text)) _headerText[header] = text = header.Content as string ?? "";
            header.Content = header.Tag as string == _ctl.SortBy ? text + (_ctl.SortDescending ? "  ▼" : "  ▲") : text;
        }
    }

    void EditRoom_Click(object sender, RoutedEventArgs e)
    {
        _ctl.RoomEditing = !_ctl.RoomEditing;
        if (_ctl.RoomEditing) StudentList.UnselectAll();
        else _ctl.SaveRoomPositions();
        ApplyView();
    }

    StudentItem? _dragged;
    ListBoxItem? _draggedTile;
    Point _dragStart;
    double _dragX, _dragY;
    bool _dragWasLoose;

    /// <summary>Moving PCs on the plan: the tile follows the mouse in half-tile steps.</summary>
    void StudentList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_ctl.RoomView || RoomPanel is not { } panel) return;
        if (!_ctl.RoomEditing)
        {
            StartBand(e);
            return;
        }
        e.Handled = true; // no selection while moving
        if (ItemsControl.ContainerFromElement(StudentList, (DependencyObject)e.OriginalSource) is not ListBoxItem tile
            || tile.DataContext is not StudentItem item) return;
        HideHover();
        _dragged = item;
        _draggedTile = tile;
        _dragStart = e.GetPosition(panel);
        _dragWasLoose = item.RoomX is null || item.RoomY is null;
        var at = panel.PlaceOf(item) ?? new Point(Math.Floor(panel.ToPlace(_dragStart).X), Math.Floor(panel.ToPlace(_dragStart).Y));
        _dragX = at.X;
        _dragY = at.Y;
        Panel.SetZIndex(tile, 10);
        panel.Frozen = true;
        StudentList.CaptureMouse();
    }

    void StudentList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_bandStart is not null)
        {
            MoveBand(e);
            return;
        }
        if (_dragged is null || RoomPanel is not { } panel) return;
        // Anywhere in the frame shown: the free border around the plan makes it grow, the strip takes the place away.
        var p = e.GetPosition(panel);
        var bounds = panel.Bounds;
        _dragged.RoomX = Math.Max(bounds.Left, Math.Min(bounds.Right, Snap(_dragX + (p.X - _dragStart.X) / panel.CellWidth)));
        _dragged.RoomY = Math.Max(bounds.Top, Math.Min(bounds.Bottom, Snap(_dragY + (p.Y - _dragStart.Y) / panel.CellHeight)));
        panel.InvalidateArrange();
        panel.InvalidateVisual();
    }

    static double Snap(double v) => Math.Round(v * 2) / 2;

    void StudentList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_bandStart is not null)
        {
            e.Handled = true;
            EndBand(e);
            return;
        }
        if (_dragged is null) return;
        e.Handled = true;
        EndDrag(drop: true);
    }

    void StudentList_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_bandStart is not null) CancelBand();
        EndDrag(drop: true);
    }

    // ---------------------------------------------------------------- selecting PCs with a rectangle on the plan

    Point? _bandStart;
    bool _bandAdds;

    /// <summary>Pressed on the empty plan (not on a PC): a rectangle follows the mouse and selects the PCs it touches.</summary>
    void StartBand(MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(StudentList, (DependencyObject)e.OriginalSource) is not null) return; // a tile: the list selects it
        e.Handled = true;
        HideHover();
        _bandStart = e.GetPosition(SelectOverlay);
        _bandAdds = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
        StudentList.Focus();
        StudentList.CaptureMouse();
    }

    Rect BandRect(MouseEventArgs e) => new(_bandStart!.Value, e.GetPosition(SelectOverlay));

    void MoveBand(MouseEventArgs e)
    {
        var r = BandRect(e);
        if (r.Width < 4 && r.Height < 4) return;
        Canvas.SetLeft(SelectBand, r.X);
        Canvas.SetTop(SelectBand, r.Y);
        SelectBand.Width = r.Width;
        SelectBand.Height = r.Height;
        SelectBand.Visibility = Visibility.Visible;
    }

    void EndBand(MouseButtonEventArgs e)
    {
        var r = BandRect(e);
        bool click = SelectBand.Visibility != Visibility.Visible;
        CancelBand();
        if (click)
        {
            // A click on the empty plan: back to "whole class" (Ctrl keeps the selection).
            if (!_bandAdds) StudentList.UnselectAll();
            return;
        }
        var touched = new List<object>();
        foreach (var item in StudentList.Items)
        {
            if (StudentList.ItemContainerGenerator.ContainerFromItem(item) is not ListBoxItem tile || !tile.IsVisible) continue;
            var bounds = tile.TransformToVisual(SelectOverlay).TransformBounds(new Rect(tile.RenderSize));
            if (bounds.IntersectsWith(r)) touched.Add(item);
        }
        if (!_bandAdds) StudentList.UnselectAll();
        foreach (var item in touched)
            if (!StudentList.SelectedItems.Contains(item)) StudentList.SelectedItems.Add(item);
    }

    void CancelBand()
    {
        _bandStart = null;
        SelectBand.Visibility = Visibility.Collapsed;
        if (StudentList.IsMouseCaptured) StudentList.ReleaseMouseCapture();
    }

    /// <summary>
    /// Dropped near a place of the room shape: exactly on it. Dropped on another PC: the two swap places.
    /// </summary>
    void EndDrag(bool drop)
    {
        var item = _dragged;
        if (item is null) return;
        _dragged = null;
        if (StudentList.IsMouseCaptured) StudentList.ReleaseMouseCapture();
        _draggedTile?.ClearValue(Panel.ZIndexProperty); // back to the style's (a tile with two names stays on top)
        _draggedTile = null;

        if (drop && item.RoomX is { } x && item.RoomY is { } y)
        {
            if (RoomPanel is { } frame && frame.InStrip(y + 0.5))
            {
                // Dropped on the strip: no place any more (back with the PCs waiting for one).
                item.RoomX = item.RoomY = null;
            }
            else
            {
                // Dropped on another PC: they swap (from the strip, the other one goes to the strip).
                var other = _ctl.Students.FirstOrDefault(s => s != item && s.RoomX is { } ox && s.RoomY is { } oy && Math.Abs(ox - x) < 0.75 && Math.Abs(oy - y) < 0.75);
                if (other is not null)
                {
                    x = other.RoomX!.Value;
                    y = other.RoomY!.Value;
                    other.RoomX = _dragWasLoose ? null : _dragX;
                    other.RoomY = _dragWasLoose ? null : _dragY;
                }
                item.RoomX = x;
                item.RoomY = y;
            }
        }
        else if (!drop && _dragWasLoose)
        {
            item.RoomX = item.RoomY = null;
        }
        _ctl.SaveRoomPositions();
        if (RoomPanel is { } panel)
        {
            panel.Frozen = false;
            panel.InvalidateMeasure();
            panel.InvalidateVisual();
        }
    }

    // ---------------------------------------------------------------- big picture under the mouse

    readonly DispatcherTimer _hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    StudentItem? _hovered;

    void Tile_MouseEnter(object sender, MouseEventArgs e)
    {
        if (_dragged is not null || (sender as ListBoxItem)?.DataContext is not StudentItem item) return;
        _hovered = item;
        HoverPopup.IsOpen = false;
        _hoverTimer.Stop();
        _hoverTimer.Start();
    }

    void Tile_MouseLeave(object sender, MouseEventArgs e)
    {
        if ((sender as ListBoxItem)?.DataContext == _hovered) HideHover();
    }

    void ShowHover()
    {
        _hoverTimer.Stop();
        if (_hovered is not { } item || _dragged is not null || !IsActive) return;
        HoverPopup.DataContext = item;
        HoverPopup.IsOpen = true;
        _ctl.Preview(item); // a sharper picture every second while the mouse stays here
    }

    void HideHover()
    {
        _hoverTimer.Stop();
        _hovered = null;
        HoverPopup.IsOpen = false;
        _ctl.Preview(null);
    }

    void NetworkTest_Click(object sender, RoutedEventArgs e) => NetworkTestWindow.Open(this, _ctl);

    async void UpgradeStudents_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = L.T("اختر مثبّت التلميذ الجديد"),
            Filter = L.T("مثبّت التلميذ|MyClassRoom-Student-Setup*.exe;TeacherHelper-Student-Setup*.exe|برامج|*.exe"),
        };
        if (dlg.ShowDialog(this) != true) return;
        var path = dlg.FileName;
        if (!TeacherController.IsStudentSetup(path))
        {
            Dialogs.Warn(L.T("هذا الملف ليس مثبّت برنامج التلميذ.\n\nاختر الملف MyClassRoom-Student-Setup.exe (الموجود بجانب مثبّت الأستاذ، في مجلد dist)، وليس البرنامج نفسه TeacherHelper.Student.exe."));
            return;
        }

        var targets = Targets();
        var version = TeacherController.SetupVersion(path);
        if (!Dialogs.Confirm(L.T("تحديث برنامج التلميذ{0}: {1}.\n", (version is null ? "" : L.T(" إلى الإصدار ") + version), TargetDescription()) +
                             L.T("يُغلق البرنامج عند التلاميذ بضع ثوانٍ ثم يعود وحده (يعود القفل أيضاً).\nالحواسيب غير المتصلة تُحدَّث عند اتصالها.\n\nهل تريد المتابعة؟")))
            return;
        try
        {
            if (await _ctl.UpgradeAsync(targets, path) == 0)
                Dialogs.Info(L.T("كل الحواسيب المحددة على هذا الإصدار بالفعل."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Warn(L.T("تعذر التحديث: ") + ex.Message);
        }
    }

    void OpenSettings(string? page = null)
    {
        var win = new SettingsWindow(_ctl, page) { Owner = this };
        if (win.ShowDialog() != true) return;
        ApplyAddons();
        _shareBar?.ShowKeys(_ctl.Settings.ShowKeys);
        if (win.NeedsRestart) RequestExit(restart: true);
    }

    GridViewColumn? _freezeColumn;
    int _freezeColumnIndex;

    /// <summary>Shows or hides what belongs to the add-ons (Settings > Add-ons) in this window.</summary>
    void ApplyAddons()
    {
        bool deepFreeze = _ctl.Settings.AddonDeepFreeze || _ctl.Settings.AddonFreez;
        StudentItem.ShowDeepFreeze = deepFreeze;
        foreach (var s in _ctl.Students) s.RefreshDeepFreeze();

        var grid = (GridView)FindResource("DetailsGrid");
        _freezeColumn ??= grid.Columns.FirstOrDefault(c => c.Header is GridViewColumnHeader { Tag: "freeze" });
        if (_freezeColumn is not null)
        {
            bool shown = grid.Columns.Contains(_freezeColumn);
            if (!deepFreeze && shown)
            {
                _freezeColumnIndex = grid.Columns.IndexOf(_freezeColumn);
                grid.Columns.Remove(_freezeColumn);
            }
            else if (deepFreeze && !shown)
            {
                grid.Columns.Insert(Math.Min(_freezeColumnIndex, grid.Columns.Count), _freezeColumn);
            }
        }
        FreezeFilterLabel.Visibility = FreezeFilterBox.Visibility = deepFreeze ? Visibility.Visible : Visibility.Collapsed;
        if (!deepFreeze && FreezeFilterBox.SelectedIndex != 0) FreezeFilterBox.SelectedIndex = 0;
    }

    void About_Click(object sender, RoutedEventArgs e) => AboutWindow.Open(this);

    // ---- share method (right-click on "share my screen"); also in Settings > Screen share

    void ShareMenu_Opened(object sender, RoutedEventArgs e)
    {
        MethodRdpItem.IsChecked = _ctl.Settings.UseRdp;
        MethodVideoItem.IsChecked = !_ctl.Settings.UseRdp;
    }

    void MethodVideo_Click(object sender, RoutedEventArgs e) => SetShareMethod(TeacherSettings.ShareVideo);

    void MethodRdp_Click(object sender, RoutedEventArgs e) => SetShareMethod(TeacherSettings.ShareRdp);

    void SetShareMethod(string method)
    {
        _ctl.Settings.ShareMethod = method;
        _ctl.Settings.Save();
        _ctl.Activity = method == TeacherSettings.ShareRdp
            ? L.T("طريقة العرض: RDP (يُطبَّق عند العرض التالي)")
            : L.T("طريقة العرض: فيديو (يُطبَّق عند العرض التالي)");
    }

    /// <summary>Entries of add-ons that are off are hidden.</summary>
    void TileMenu_Opened(object sender, RoutedEventArgs e)
    {
        foreach (var item in ((ContextMenu)sender).Items.OfType<MenuItem>())
            if (item.Tag is "addon-resolution")
                item.Visibility = _ctl.Settings.AddonResolution ? Visibility.Visible : Visibility.Collapsed;
    }

    void Resolution_Click(object sender, RoutedEventArgs e) => ResolutionDialog.Open(this, _ctl, Targets(), TargetDescription());

    // ---------------------------------------------------------------- selection & zoom

    void SelectAll_Click(object sender, RoutedEventArgs e) => StudentList.SelectAll();

    void SelectNone_Click(object sender, RoutedEventArgs e) => StudentList.UnselectAll();

    void StudentList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelectionText();

    /// <summary>Clicking the empty area clears the selection (back to "whole class").</summary>
    void StudentList_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is ScrollViewer || e.OriginalSource is WrapPanel || e.OriginalSource is RoomPanel) StudentList.UnselectAll();
    }

    void ZoomIn_Click(object sender, RoutedEventArgs e) => _ctl.TileWidth += 30;

    void ZoomOut_Click(object sender, RoutedEventArgs e) => _ctl.TileWidth -= 30;

    /// <summary>Pick the largest tile size that shows every PC without scrolling.</summary>
    void ZoomFit_Click(object sender, RoutedEventArgs e)
    {
        int n = Math.Max(1, _ctl.Students.Count);
        double w = StudentList.ActualWidth - 40, h = StudentList.ActualHeight - 10;
        for (double tile = 420; tile >= 140; tile -= 10)
        {
            double cellW = tile + 16, cellH = Math.Round(tile * 0.6) + 4 + 44 + 16;
            int perRow = Math.Max(1, (int)(w / cellW));
            int rows = (int)Math.Ceiling(n / (double)perRow);
            if (rows * cellH <= h)
            {
                _ctl.TileWidth = tile;
                return;
            }
        }
        _ctl.TileWidth = 140;
    }

    // ---------------------------------------------------------------- closing

    WindowState _shownState = WindowState.Maximized;

    /// <summary>Back from the tray (or the program was started again): show and bring to the front.</summary>
    public void ShowDashboard()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = _shownState;
        Activate();
        Native.ForceForeground(new System.Windows.Interop.WindowInteropHelper(this).Handle);
    }

    /// <summary>The close button only hides the dashboard (the class stays connected).</summary>
    public event Action? HiddenToTray;

    /// <summary>Really close (tray "Exit" / "Restart", Windows shutting down); asks first if PCs are locked.</summary>
    public void RequestExit(bool restart = false)
    {
        _exitRequested = true;
        RestartRequested = restart;
        Close();
    }

    /// <summary>The program starts again once this window has closed.</summary>
    public bool RestartRequested { get; private set; }

    bool _exitRequested;

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _closingConfirmed) return;
        if (!_exitRequested)
        {
            e.Cancel = true;
            _ctl.Settings.Save();
            Hide();
            HiddenToTray?.Invoke();
            return;
        }

        bool anyLocked = _ctl.Students.Any(s => s.Online && (s.Locked || s.Viewing));
        if (!anyLocked && !_ctl.IsSharing && _ctl.Quiz is null)
        {
            _ctl.Settings.Save();
            return;
        }

        e.Cancel = true;
        var answer = Dialogs.YesNoCancel(L.T("بعض الحواسيب مقفلة أو تعرض شاشتك أو فيها اختبار.\n\nنعم: فتح كل الحواسيب (وإنهاء الاختبار) ثم الخروج\nلا: الخروج دون فتحها (تُفتح تلقائياً بعد بضع دقائق)"));
        if (answer == MessageBoxResult.Cancel)
        {
            _exitRequested = false;
            RestartRequested = false;
            return;
        }

        _shareBar?.Close();
        if (answer == MessageBoxResult.Yes && _ctl.Quiz is not null) await _ctl.StopQuizAsync();
        else _ctl.SaveQuizNow();
        if (_ctl.IsSharing) await _ctl.StopShareAsync();
        if (answer == MessageBoxResult.Yes) await _ctl.UnlockAsync(_ctl.Students.ToList());
        await Task.Delay(500); // let the last messages leave
        _ctl.Settings.Save();
        _closingConfirmed = true;
        Close();
    }

    bool _closingConfirmed;
}
